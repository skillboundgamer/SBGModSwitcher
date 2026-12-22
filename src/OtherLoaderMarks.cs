namespace ModSwitcher2;

/// <summary>The files and marks another mod loader leaves in a game folder. Read only: this app never writes or removes them.
/// The only place in this source that holds them (tests/test_switcher2_neutral_words.py).</summary>
public static class OtherLoaderMarks
{
    /// <summary>Its install receipt: there = installed.</summary>
    public const string Receipt = @"mod\_votg_receipt.json";
    /// <summary>The originals of the files it replaced; an uninstall leaves this folder.</summary>
    public const string BackupDir = @"mod\_votg_backup";
    /// <summary>The start of every path it adds under mod\ (lower case).</summary>
    public static string Prefix => Receipt[..Receipt.IndexOf("receipt", StringComparison.Ordinal)];
    /// <summary>The size of its winmm.dll.</summary>
    public const long WinmmBytes = 1832960;
    /// <summary>The start of its own function names in a Kratos script.</summary>
    public static ReadOnlySpan<byte> Script => "VOTG_"u8;
    /// <summary>The one version our hook was tried with: the start of the receipt's payload and loader values.</summary>
    public const string KnownPayload = "70e89488cadcba7a", KnownLoader = "0b3b7acf";
}
