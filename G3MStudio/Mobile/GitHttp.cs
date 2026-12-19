using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LibGit2Sharp;

namespace G3MStudio.Mobile;

/// <summary>
/// Git smart HTTP subtransport backed by <see cref="HttpClient"/>. The Android build of native libgit2 has no TLS,
/// so every <c>https://</c> and <c>http://</c> remote goes through managed networking here.
/// </summary>
internal sealed class GitHttp : RpcSmartSubtransport
{
    private const int MaxRedirects = 10;

    // Android's default native handler does not support synchronous Send; SocketsHttpHandler does and uses the platform TLS and trust store.
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromMinutes(5),
    };

    // SmartSubtransportStream catches exceptions without copying the message to libgit2's error slot,
    // so keep the failure text on the calling thread for Git.cs to report.
    internal static readonly ThreadLocal<string?> LastError = new();

    internal static TimeSpan ReadTimeout { get; set; } = TimeSpan.FromMinutes(5);

    private Uri? _baseUri;
    private AuthenticationHeaderValue? _auth;
    private string? _authHost;

    protected override SmartSubtransportStream Action(string url, GitSmartSubtransportAction action)
    {
        LastError.Value = null;

        var incoming = ParseBase(url, out var auth);
        if (_baseUri is null)
        {
            _baseUri = incoming;
            _auth = auth;
            _authHost = auth is not null ? incoming.Host : null;
        }
        else if (auth is not null && _auth is null)
        {
            _auth = auth;
            _authHost = incoming.Host;
        }

        var (method, suffix, requestType, responseType) = action switch
        {
            GitSmartSubtransportAction.UploadPackList => (HttpMethod.Get, "/info/refs?service=git-upload-pack", null, "application/x-git-upload-pack-advertisement"),
            GitSmartSubtransportAction.UploadPack => (HttpMethod.Post, "/git-upload-pack", "application/x-git-upload-pack-request", "application/x-git-upload-pack-result"),
            GitSmartSubtransportAction.ReceivePackList => (HttpMethod.Get, "/info/refs?service=git-receive-pack", null, "application/x-git-receive-pack-advertisement"),
            GitSmartSubtransportAction.ReceivePack => (HttpMethod.Post, "/git-receive-pack", "application/x-git-receive-pack-request", "application/x-git-receive-pack-result"),
            _ => throw new InvalidOperationException($"Unsupported git HTTP action: {action}"),
        };

        return new GitHttpStream(this, method, suffix, requestType, responseType);
    }

    protected override void Close()
    {
        _baseUri = null;
        _auth = null;
        _authHost = null;
        base.Close();
    }

    private Uri BuildEndpoint(string suffix)
    {
        var baseUri = _baseUri ?? throw new InvalidOperationException("Git HTTP subtransport has no base URL.");
        return new Uri(baseUri.AbsoluteUri.TrimEnd('/') + suffix);
    }

    private void ApplyRedirect(Uri redirected, string suffix)
    {
        // A redirect on /info/refs?service=... moves the repository base URL for the follow-up POST too.
        var absolute = redirected.AbsoluteUri;
        if (absolute.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            var nextBase = new Uri(absolute[..^suffix.Length]);
            if (!string.Equals(nextBase.Host, _authHost, StringComparison.OrdinalIgnoreCase))
            {
                _auth = null;
                _authHost = null;
            }

            _baseUri = nextBase;
        }
    }

    private (Uri Uri, HttpMethod Method, AuthenticationHeaderValue? Auth, string? AuthHost) ResolveRedirect(
        Uri currentUri,
        Uri location,
        HttpStatusCode status,
        HttpMethod currentMethod,
        AuthenticationHeaderValue? currentAuth,
        string? currentAuthHost,
        string suffix)
    {
        var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
        // A token must never travel in clear text: refuse a move from https down to http.
        if (currentUri.Scheme == Uri.UriSchemeHttps && nextUri.Scheme != Uri.UriSchemeHttps)
            throw new HttpRequestException("The remote redirected from https to an insecure address.");

        // Strip any credentials embedded in the redirect target and avoid sending old credentials to a new host.
        if (!string.IsNullOrEmpty(nextUri.UserInfo))
        {
            nextUri = ParseBase(nextUri.AbsoluteUri, out var nextAuth);
            currentAuth = nextAuth;
            currentAuthHost = nextAuth is not null ? nextUri.Host : null;
        }
        else if (!string.Equals(nextUri.Host, currentAuthHost, StringComparison.OrdinalIgnoreCase))
        {
            currentAuth = null;
            currentAuthHost = null;
        }

        if (currentMethod == HttpMethod.Get) ApplyRedirect(nextUri, suffix);
        var nextMethod = status == HttpStatusCode.SeeOther ? HttpMethod.Get : currentMethod;
        return (nextUri, nextMethod, currentAuth, currentAuthHost);
    }

    private bool TryAcquireCredentials(Uri currentUri, out AuthenticationHeaderValue? auth, out string? authHost)
    {
        if (AcquireCredentials(out var cred, null, typeof(UsernamePasswordCredentials)) == 0
            && cred is UsernamePasswordCredentials userPass)
        {
            auth = BasicHeader(userPass.Username ?? "", userPass.Password ?? "");
            authHost = currentUri.Host;
            _auth = auth;
            _authHost = authHost;
            return true;
        }

        auth = null;
        authHost = null;
        return false;
    }

    private static void ValidateResponse(HttpResponseMessage response, string expectedMediaType)
    {
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            var reason = response.ReasonPhrase ?? response.StatusCode.ToString();
            response.Dispose();
            throw new HttpRequestException($"HTTP request failed with status {status} ({reason}).");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.Equals(mediaType, expectedMediaType, StringComparison.OrdinalIgnoreCase))
        {
            response.Dispose();
            throw new HttpRequestException($"Unexpected content type '{mediaType ?? ""}' from remote (expected '{expectedMediaType}').");
        }
    }

    private static bool IsRedirect(HttpStatusCode code) => code is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private static Uri ParseBase(string url, out AuthenticationHeaderValue? auth)
    {
        var builder = new UriBuilder(url);
        auth = null;
        if (!string.IsNullOrEmpty(builder.UserName) || !string.IsNullOrEmpty(builder.Password))
        {
            var user = Uri.UnescapeDataString(builder.UserName);
            var pass = Uri.UnescapeDataString(builder.Password);
            auth = BasicHeader(user, pass);
            builder.UserName = "";
            builder.Password = "";
        }

        // UriBuilder adds :80 or :443 when the port is the scheme default; Uri.AbsoluteUri stays clean when Port is -1.
        if ((builder.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) && builder.Port == 443)
            || (builder.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && builder.Port == 80))
            builder.Port = -1;

        return builder.Uri;
    }

    private static AuthenticationHeaderValue BasicHeader(string user, string password) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Streams are released by libgit2 through Free.")]
    private sealed class GitHttpStream : SmartSubtransportStream
    {
        private readonly GitHttp _parent;
        private readonly HttpMethod _method;
        private readonly string _suffix;
        private readonly string? _requestType;
        private readonly string _responseType;
        private string? _bodyPath;
        private FileStream? _bodyFile;
        private HttpResponseMessage? _response;
        private Stream? _responseStream;
        private byte[]? _readBuffer;

        public GitHttpStream(GitHttp parent, HttpMethod method, string suffix, string? requestType, string responseType)
            : base(parent)
        {
            _parent = parent;
            _method = method;
            _suffix = suffix;
            _requestType = requestType;
            _responseType = responseType;
        }

        public override int Write(Stream dataStream, long length)
        {
            try
            {
                if (_bodyFile is null)
                {
                    _bodyPath = Path.Combine(Path.GetTempPath(), $"git-http-{Guid.NewGuid():N}.tmp");
                    _bodyFile = new FileStream(_bodyPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 81920);
                }

                var chunk = new byte[(int)Math.Min(81920, Math.Max(length, 1))];
                var remaining = length;
                while (remaining > 0)
                {
                    var read = dataStream.Read(chunk, 0, (int)Math.Min(chunk.Length, remaining));
                    if (read == 0) throw new EndOfStreamException("Short read while buffering HTTP request body.");
                    _bodyFile.Write(chunk, 0, read);
                    remaining -= read;
                }

                return 0;
            }
            catch (Exception e)
            {
                LastError.Value = e.Message;
                throw;
            }
        }

        public override int Read(Stream dataStream, long length, out long bytesRead)
        {
            bytesRead = 0;
            try
            {
                var responseStream = _responseStream ??= OpenResponse();
                _readBuffer ??= new byte[65536];
                var toRead = (int)Math.Min(_readBuffer.Length, length);
                // libgit2 reads synchronously: a stalled read is ended by closing the stream under it
                using var timeout = new CancellationTokenSource(ReadTimeout);
                using var closeOnTimeout = timeout.Token.Register(responseStream.Dispose);
                int read;
                try
                {
                    read = responseStream.Read(_readBuffer, 0, toRead);
                }
                catch (Exception e) when (timeout.IsCancellationRequested && e is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    throw new TimeoutException("The HTTP response timed out.", e);
                }

                if (read > 0)
                {
                    dataStream.Write(_readBuffer, 0, read);
                    bytesRead = read;
                }

                return 0;
            }
            catch (Exception e)
            {
                LastError.Value = e.Message;
                throw;
            }
        }

        private HttpRequestMessage BuildRequest(HttpMethod currentMethod, Uri currentUri, AuthenticationHeaderValue? currentAuth, string? currentAuthHost)
        {
            var request = new HttpRequestMessage(currentMethod, currentUri);
            request.Headers.UserAgent.ParseAdd("git/2.0 (G3MStudio)");
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            request.Headers.Pragma.ParseAdd("no-cache");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(_responseType));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
            if (currentAuth is not null && string.Equals(currentUri.Host, currentAuthHost, StringComparison.OrdinalIgnoreCase))
                request.Headers.Authorization = currentAuth;

            if (currentMethod == HttpMethod.Post)
            {
                HttpContent payload = _bodyPath is not null
                    ? new StreamContent(new FileStream(_bodyPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920))
                    : new ByteArrayContent([]);
                if (_requestType is not null) payload.Headers.ContentType = new MediaTypeHeaderValue(_requestType);
                request.Content = payload;
            }

            return request;
        }

        private Stream OpenResponse()
        {
            _bodyFile?.Dispose();
            _bodyFile = null;

            var currentUri = _parent.BuildEndpoint(_suffix);
            var currentMethod = _method;
            var currentAuth = _parent._auth;
            var currentAuthHost = _parent._authHost;
            var triedAcquire = false;

            try
            {
                for (var redirects = 0; redirects <= MaxRedirects; redirects++)
                {
                    using var request = BuildRequest(currentMethod, currentUri, currentAuth, currentAuthHost);
                    var response = Client.Send(request, HttpCompletionOption.ResponseHeadersRead);
                    var status = response.StatusCode;
                    if (IsRedirect(status) && response.Headers.Location is { } location)
                    {
                        response.Dispose();
                        if (redirects == MaxRedirects) throw new HttpRequestException("Too many HTTP redirects.");
                        (currentUri, currentMethod, currentAuth, currentAuthHost) =
                            _parent.ResolveRedirect(currentUri, location, status, currentMethod, currentAuth, currentAuthHost, _suffix);
                        continue;
                    }

                    if (status == HttpStatusCode.Unauthorized && !triedAcquire)
                    {
                        triedAcquire = true;
                        if (_parent.TryAcquireCredentials(currentUri, out var acquiredAuth, out var acquiredHost))
                        {
                            response.Dispose();
                            (currentAuth, currentAuthHost) = (acquiredAuth, acquiredHost);
                            continue;
                        }
                    }

                    ValidateResponse(response, _responseType);
                    _response = response;
                    return _responseStream = response.Content.ReadAsStream();
                }

                throw new HttpRequestException("Too many HTTP redirects.");
            }
            finally
            {
                DeleteBodyFile();
            }
        }

        private void DeleteBodyFile()
        {
            _bodyFile?.Dispose();
            _bodyFile = null;
            if (_bodyPath is null) return;
            var path = _bodyPath;
            _bodyPath = null;
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Telemetry.Log(SentryLogLevel.Warning, "git request body cleanup failed", ("error", e.GetType().Name));
            }
        }

        protected override void Free()
        {
            _responseStream?.Dispose();
            _responseStream = null;
            _response?.Dispose();
            _response = null;
            DeleteBodyFile();
            base.Free();
        }
    }
}
