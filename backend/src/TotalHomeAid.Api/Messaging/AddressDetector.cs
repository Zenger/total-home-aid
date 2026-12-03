using System.Text;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Messaging;

/// <summary>Spots the job's street address in a chat message, allowing for case, punctuation and abbreviations.</summary>
public static class AddressDetector
{
    private static readonly Dictionary<string, string> Abbreviations = new()
    {
        ["street"] = "st", ["avenue"] = "ave", ["road"] = "rd", ["drive"] = "dr", ["lane"] = "ln",
        ["boulevard"] = "blvd", ["court"] = "ct", ["place"] = "pl", ["terrace"] = "ter", ["circle"] = "cir",
        ["highway"] = "hwy", ["parkway"] = "pkwy", ["north"] = "n", ["south"] = "s", ["east"] = "e", ["west"] = "w",
        ["apartment"] = "apt", ["suite"] = "ste",
    };

    public static bool Contains(string? text, JobAddress? address)
    {
        if (string.IsNullOrWhiteSpace(text) || address is null) return false;
        var line1 = Normalize(address.Line1);
        return line1.Length >= 5 && $" {Normalize(text)} ".Contains($" {line1} ", StringComparison.Ordinal);
    }

    private static string Normalize(string value)
    {
        var cleaned = new StringBuilder(value.Length);
        foreach (var c in value.ToLowerInvariant()) cleaned.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return string.Join(' ', cleaned.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => Abbreviations.GetValueOrDefault(word, word)));
    }
}
