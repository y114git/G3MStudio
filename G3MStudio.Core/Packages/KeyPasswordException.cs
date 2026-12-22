using System.Security.Cryptography;

namespace G3MStudio.Core.Packages;

/// <summary>A key of a keystore has a password of its own, so the password of the keystore does not open it.</summary>
public sealed class KeyPasswordException(string alias, Exception inner) : CryptographicException(inner.Message, inner)
{
    public string Alias { get; } = alias;
}
