using System.Text.RegularExpressions;

namespace KnowledgeBase.Application.Rag;

/// <summary>Flags likely secrets/PII in transcripts and documents before AI processing. Advisory only.</summary>
public static partial class SensitiveContentScanner
{
    public sealed record Finding(string Kind, int Line, string Preview);

    private static readonly (string Kind, Regex Pattern)[] Rules =
    [
        ("Email address", EmailRegex()),
        ("Password or secret", SecretRegex()),
        ("Connection string", ConnectionStringRegex()),
        ("API key / token", ApiKeyRegex()),
        ("Private key", PrivateKeyRegex()),
        ("Phone number", PhoneRegex())
    ];

    public static IReadOnlyList<Finding> Scan(string text, int maxFindings = 50)
    {
        var findings = new List<Finding>();
        var lines = (text ?? string.Empty).Split('\n');
        for (var i = 0; i < lines.Length && findings.Count < maxFindings; i++)
        {
            foreach (var (kind, pattern) in Rules)
            {
                var m = pattern.Match(lines[i]);
                if (!m.Success) continue;
                findings.Add(new Finding(kind, i + 1, Mask(m.Value)));
                break;
            }
        }
        return findings;
    }

    /// <summary>Redacts secrets from model output or logs.</summary>
    public static string Redact(string text)
    {
        var result = text ?? string.Empty;
        foreach (var (kind, pattern) in Rules.Where(r => r.Kind is not ("Email address" or "Phone number")))
            result = pattern.Replace(result, "[REDACTED]");
        return result;
    }

    private static string Mask(string value) => value.Length <= 6 ? "***" : value[..3] + new string('*', Math.Min(12, value.Length - 3));

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|secret|client_secret)\s*[:=]\s*\S{4,}")]
    private static partial Regex SecretRegex();

    [GeneratedRegex(@"(?i)(server|data source)\s*=\s*[^;]+;.*(password|pwd)\s*=\s*[^;]+")]
    private static partial Regex ConnectionStringRegex();

    [GeneratedRegex(@"\b(sk-[A-Za-z0-9]{20,}|gsk_[A-Za-z0-9]{20,}|AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{30,}|eyJ[A-Za-z0-9_-]{20,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,})")]
    private static partial Regex ApiKeyRegex();

    [GeneratedRegex(@"-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----")]
    private static partial Regex PrivateKeyRegex();

    [GeneratedRegex(@"(?<!\d)(\+\d{1,3}[ -]?)?(\d{5}[ -]?\d{5}|\(?\d{3}\)?[ -]?\d{3}[ -]?\d{4})(?!\d)")]
    private static partial Regex PhoneRegex();
}
