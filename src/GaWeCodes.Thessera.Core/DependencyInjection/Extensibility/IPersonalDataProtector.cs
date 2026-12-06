using System.Reflection;

namespace GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;

/// <summary>
/// Encrypts and decrypts the <c>[PersonalData]</c> properties a state store keeps in columns of their
/// own, under the key of the data subject the state declares.
/// </summary>
/// <remarks>
/// Register it as a singleton. A state store that finds none stores marked properties in plaintext.
/// </remarks>
public interface IPersonalDataProtector
{
    /// <summary>
    /// Tells whether stored text is already protected under the data subject <paramref name="owner"/> names.
    /// </summary>
    /// <param name="owner">The object whose <c>[DataSubject]</c> names the subject.</param>
    /// <param name="storedValue">The text read from the column.</param>
    /// <returns>
    /// <see langword="false"/> for plaintext and for text protected under another subject, so the
    /// value has to be protected anew.
    /// </returns>
    bool IsProtected(object owner, string? storedValue);

    /// <summary>
    /// Turns the value of a marked property into the text stored in its column.
    /// </summary>
    /// <param name="owner">
    /// The object whose <c>[DataSubject]</c> names the subject: the one declaring the property, or the
    /// nearest one enclosing it that declares a subject.
    /// </param>
    /// <param name="member">The marked property.</param>
    /// <param name="value">The value to store.</param>
    /// <returns>The stored text, or <see langword="null"/> when <paramref name="value"/> is.</returns>
    string? Protect(object owner, PropertyInfo member, object? value);

    /// <summary>
    /// Protects a value that is already stored, in plaintext or under another subject.
    /// </summary>
    /// <param name="owner">The object whose <c>[DataSubject]</c> names the subject.</param>
    /// <param name="member">The marked property.</param>
    /// <param name="value">The value already stored.</param>
    /// <param name="storedValue">
    /// The text to store. Where <see cref="Protect"/> refuses a subject that was erased, text that reads
    /// as erased, so the plaintext is overwritten rather than kept.
    /// </param>
    /// <returns>
    /// <see langword="false"/> when this host cannot tell whether the subject was erased, so the stored
    /// value has to be left as it is.
    /// </returns>
    bool TryReseal(object owner, PropertyInfo member, object? value, out string? storedValue);

    /// <summary>
    /// Turns the stored text of a marked property back into its value, or into its fallback once the
    /// subject's key is gone.
    /// </summary>
    /// <param name="member">The marked property.</param>
    /// <param name="storedValue">The text read from the column.</param>
    /// <returns>A value of the property's type.</returns>
    object? Unprotect(PropertyInfo member, string? storedValue);
}
