using System.Text.RegularExpressions;

namespace ArchiveAgent.Core.Agents;

/// <summary>
/// Deterministic backstop for PII the model failed to label. Matches identifiers with a recognisable
/// shape: email, US phone, US SSN, payment card (Luhn-checked). It cannot recognise names or addresses,
/// so it narrows the risk of a wrong PII label; it does not remove it.
/// </summary>
public static class PiiScreen
{
    // NonBacktracking keeps matching linear in the input: record content is untrusted.
    private const RegexOptions Options =
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex Email = new(@"[a-z0-9._%+-]+@[a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,}", Options);
    private static readonly Regex Ssn = new(@"\b[0-9]{3}-[0-9]{2}-[0-9]{4}\b", Options);
    private static readonly Regex Phone = new(@"(\([0-9]{3}\) ?|\b[0-9]{3}[ .-])[0-9]{3}[ .-][0-9]{4}\b", Options);
    private static readonly Regex Card = new(@"\b[0-9]([ -]?[0-9]){12,18}\b", Options);

    /// <summary>Returns the kind of identifier found, or null. Never returns the matched text, so it is safe to log.</summary>
    public static string? Find(params string?[] fields)
    {
        foreach (var text in fields)
        {
            if (string.IsNullOrEmpty(text)) continue;
            if (Email.IsMatch(text)) return "email address";
            if (Ssn.IsMatch(text)) return "social security number";
            if (Phone.IsMatch(text)) return "phone number";
            foreach (Match m in Card.Matches(text))
                if (PassesLuhn(m.Value)) return "payment card number";
        }
        return null;
    }

    private static bool PassesLuhn(string candidate)
    {
        var sum = 0;
        var doubleIt = false;
        for (var i = candidate.Length - 1; i >= 0; i--)
        {
            if (candidate[i] is < '0' or > '9') continue;
            var digit = candidate[i] - '0';
            if (doubleIt && (digit *= 2) > 9) digit -= 9;
            sum += digit;
            doubleIt = !doubleIt;
        }
        return sum % 10 == 0;
    }
}
