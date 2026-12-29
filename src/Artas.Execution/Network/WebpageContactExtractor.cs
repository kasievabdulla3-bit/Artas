using System.Text.RegularExpressions;

namespace Artas.Execution.Network;

internal static partial class WebpageContactExtractor
{
    private const int MaxDistinctValues = 20;
    private const int MaxContactPageLinks = 5;

    public static WebpageContactExtraction Extract(string visibleText, IReadOnlyList<HtmlLink> exactContactLinks, IReadOnlyList<HtmlLink> pageLinks)
    {
        var emails = new List<string>();
        var emailSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exactPhones = new List<string>();
        var exactPhoneSet = new HashSet<string>(StringComparer.Ordinal);
        var possiblePhones = new List<string>();
        var possiblePhoneSet = new HashSet<string>(StringComparer.Ordinal);
        var omittedEmails = 0;
        var omittedPhones = 0;

        foreach (var link in exactContactLinks)
        {
            if (!Uri.TryCreate(link.Url, UriKind.Absolute, out var uri))
            {
                continue;
            }

            if (uri.Scheme == "mailto")
            {
                var recipientList = uri.AbsoluteUri["mailto:".Length..].Split('?', 2)[0];
                foreach (var recipient in recipientList.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var address = Uri.UnescapeDataString(recipient).Trim();
                    if (FullEmailRegex().IsMatch(address) && !AddBounded(emails, emailSet, address))
                    {
                        omittedEmails++;
                    }
                }
            }
            else if (uri.Scheme == "tel")
            {
                var value = uri.AbsoluteUri["tel:".Length..].Split(['?', ';'], 2, StringSplitOptions.TrimEntries)[0];
                if (TryNormalizePhone(Uri.UnescapeDataString(value), exactLink: true, out var phone) && !AddBounded(exactPhones, exactPhoneSet, phone))
                {
                    omittedPhones++;
                }
            }
        }

        foreach (Match match in EmailRegex().Matches(visibleText))
        {
            var email = match.Value.TrimEnd('.', ',', ';', ':', ')', ']');
            if (FullEmailRegex().IsMatch(email) && !AddBounded(emails, emailSet, email))
            {
                omittedEmails++;
            }
        }

        foreach (Match match in PhoneCandidateRegex().Matches(visibleText))
        {
            var end = match.Index + match.Length;
            if ((match.Index > 0 && visibleText[match.Index - 1] == '@') || (end < visibleText.Length && visibleText[end] == '@'))
            {
                continue;
            }

            if (TryNormalizePhone(match.Value, exactLink: false, out var phone)
                && !exactPhoneSet.Contains(phone)
                && !AddBounded(possiblePhones, possiblePhoneSet, phone))
            {
                omittedPhones++;
            }
        }

        var relevantPages = pageLinks
            .Where(link => IsContactPageHint(link.Label) || IsContactPageHint(link.Url))
            .DistinctBy(link => link.Url, StringComparer.Ordinal)
            .Take(MaxContactPageLinks)
            .ToArray();
        return new WebpageContactExtraction(emails, exactPhones, possiblePhones, relevantPages, omittedEmails, omittedPhones);
    }

    private static bool AddBounded(List<string> values, HashSet<string> seen, string value)
    {
        if (!seen.Add(value))
        {
            return true;
        }

        if (values.Count >= MaxDistinctValues)
        {
            return false;
        }

        values.Add(value);
        return true;
    }

    private static bool TryNormalizePhone(string value, bool exactLink, out string phone)
    {
        phone = string.Empty;
        var normalized = WhitespaceRegex().Replace(value.Trim(), " ").Trim();
        if (normalized.Length is < 4 or > 32 || !PhoneShapeRegex().IsMatch(normalized))
        {
            return false;
        }

        var digits = normalized.Count(char.IsAsciiDigit);
        if (digits is < 4 or > 15 || (!exactLink && digits < 7))
        {
            return false;
        }

        if (!exactLink && (DateLikeRegex().IsMatch(normalized) || Ipv4LikeRegex().IsMatch(normalized)))
        {
            return false;
        }

        phone = normalized;
        return true;
    }

    private static bool IsContactPageHint(string value)
    {
        var normalized = value.ToLowerInvariant();
        return normalized.Contains("contact", StringComparison.Ordinal)
            || normalized.Contains("support", StringComparison.Ordinal)
            || normalized.Contains("about", StringComparison.Ordinal)
            || normalized.Contains("impressum", StringComparison.Ordinal)
            || normalized.Contains("feedback", StringComparison.Ordinal)
            || normalized.Contains("контакт", StringComparison.Ordinal)
            || normalized.Contains("поддерж", StringComparison.Ordinal)
            || normalized.Contains("о-нас", StringComparison.Ordinal)
            || normalized.Contains("о нас", StringComparison.Ordinal);
    }

    [GeneratedRegex("[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\\.[A-Za-z]{2,24}", RegexOptions.NonBacktracking)]
    private static partial Regex EmailRegex();

    [GeneratedRegex("^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\\.[A-Za-z]{2,24}$", RegexOptions.NonBacktracking)]
    private static partial Regex FullEmailRegex();

    [GeneratedRegex("(?<![A-Za-z0-9_])(?:\\+?[0-9][0-9\\s()-]{5,28}[0-9])(?![A-Za-z0-9_])")]
    private static partial Regex PhoneCandidateRegex();

    [GeneratedRegex("^\\+?[0-9][0-9\\s()-]*[0-9]$", RegexOptions.NonBacktracking)]
    private static partial Regex PhoneShapeRegex();

    [GeneratedRegex("^\\d{4}[-.]\\d{1,2}[-.]\\d{1,2}$", RegexOptions.NonBacktracking)]
    private static partial Regex DateLikeRegex();

    [GeneratedRegex("^(?:\\d{1,3}\\.){3}\\d{1,3}$", RegexOptions.NonBacktracking)]
    private static partial Regex Ipv4LikeRegex();

    [GeneratedRegex("\\s+", RegexOptions.NonBacktracking)]
    private static partial Regex WhitespaceRegex();
}

internal sealed record WebpageContactExtraction(
    IReadOnlyList<string> Emails,
    IReadOnlyList<string> ExactPhones,
    IReadOnlyList<string> PossiblePhones,
    IReadOnlyList<HtmlLink> RelevantContactPages,
    int OmittedEmailCount,
    int OmittedPhoneCount);
