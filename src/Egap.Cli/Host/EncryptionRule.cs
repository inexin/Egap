namespace Egap.Cli.Host;

/// <summary>
/// The one rule for what egap makes from an encrypted PDF: the output keeps the file's encryption, or the command refuses and
/// says how to remove the encryption first. Nothing is decrypted without being asked for.
/// </summary>
internal static class EncryptionRule
{
    /// <summary>The refusal of a command or step whose output could not be encrypted as its input is.</summary>
    /// <param name="why">What would be written without encryption, and what to do instead.</param>
    public static InvalidOperationException Refusal(string why) => new($"{why} Nothing was written.");
}
