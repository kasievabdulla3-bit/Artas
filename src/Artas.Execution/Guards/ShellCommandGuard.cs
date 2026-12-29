using System.Text.RegularExpressions;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Execution.Contracts;

namespace Artas.Execution.Guards;

public sealed partial class ShellCommandGuard : IShellCommandGuard
{
    public CommandGuardReport Evaluate(ShellCommandRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Command))
        {
            return CommandGuardReport.Blocked(CommandBlockReason.EmptyCommand, "Command is empty.");
        }

        if (request.Command.Contains('\0'))
        {
            return CommandGuardReport.Blocked(CommandBlockReason.InvalidCommand, "Command contains a NUL byte.");
        }

        TrustedRoot root;
        try
        {
            root = TrustedRoot.Create(request.TrustedRootPath);
        }
        catch (ArtasException ex)
        {
            return CommandGuardReport.Blocked(CommandBlockReason.PathOutsideTrustedRoot, ex.UserMessage, [ex.TechnicalDetails ?? request.TrustedRootPath]);
        }

        var evidence = new List<string>();
        if (ContainsReservedArtasStateReference(request.Command))
        {
            evidence.Add("reserved Artas recovery-state path");
            return CommandGuardReport.Blocked(
                CommandBlockReason.ReservedRecoveryStateAccess,
                "Command references reserved Artas recovery state and is blocked outside dedicated recovery tools.",
                evidence);
        }

        if (ObfuscatedExecutionPattern().IsMatch(request.Command))
        {
            evidence.Add("dynamic or encoded execution pattern");
            return CommandGuardReport.Blocked(
                CommandBlockReason.DangerousOrObfuscatedCommand,
                "Command uses encoded/dynamic execution, so its real behavior cannot be proven before running.",
                evidence);
        }

        if (CredentialAccessPattern().IsMatch(request.Command))
        {
            evidence.Add("credential or secret store path");
            return CommandGuardReport.Blocked(
                CommandBlockReason.SecretOrCredentialAccess,
                "Command appears to access credential or secret-store locations.",
                evidence);
        }

        foreach (var token in ExtractPathLikeTokens(request.Command))
        {
            try
            {
                SafePathResolver.ResolveWithin(root, token, mustExist: false);
            }
            catch (ArtasException ex) when (ex.Code is ArtasErrorCode.PathOutsideTrustedRoot or ArtasErrorCode.PathUsesUnsafeLink or ArtasErrorCode.ProtectedPath)
            {
                evidence.Add(token);
                return CommandGuardReport.Blocked(
                    ex.Code == ArtasErrorCode.PathUsesUnsafeLink
                        ? CommandBlockReason.UnsafeLinkInPath
                        : ex.Code == ArtasErrorCode.ProtectedPath
                            ? CommandBlockReason.ReservedRecoveryStateAccess
                            : CommandBlockReason.PathOutsideTrustedRoot,
                    ex.Code == ArtasErrorCode.ProtectedPath
                        ? "Command references reserved Artas recovery state and is blocked outside dedicated recovery tools."
                        : "Command references a path outside the trusted project folder or crosses an unsafe link.",
                    evidence);
            }
        }

        if (DestructivePattern().IsMatch(request.Command))
        {
            evidence.Add("destructive filesystem operation");
            return CommandGuardReport.Allowed(
                CommandRisk.High,
                "Command contains a destructive filesystem operation and requires explicit exact-target confirmation before execution.",
                evidence);
        }

        if (MutationPattern().IsMatch(request.Command))
        {
            return CommandGuardReport.Allowed(CommandRisk.Moderate, "Command mutates project state and must be auditable/cancellable.", evidence);
        }

        return CommandGuardReport.Allowed(CommandRisk.Low, "No high-risk command pattern was detected by the static guard; runtime sandbox enforcement is still required.", evidence);
    }

    private static bool ContainsReservedArtasStateReference(string command)
    {
        foreach (var rawToken in command.Split([' ', '\t', '\r', '\n', ';', '&', '|', '<', '>'], StringSplitOptions.RemoveEmptyEntries))
        {
            var token = rawToken.Trim('\'', '"');
            if (token.Length < ArtasReservedPathNames.InternalStateDirectoryName.Length)
            {
                continue;
            }

            if (token.Replace('\\', '/').Split('/').Any(ArtasReservedPathNames.IsReservedComponent))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> ExtractPathLikeTokens(string command)
    {
        foreach (Match match in QuotedPathPattern().Matches(command))
        {
            yield return match.Groups[1].Value;
        }

        foreach (Match match in UnquotedPathPattern().Matches(command))
        {
            var token = match.Value.Trim();
            if (token.StartsWith('-') || token.Contains('*') || token.Contains('?'))
            {
                continue;
            }

            yield return token;
        }
    }

    [GeneratedRegex("(?i)(invoke-expression|\\biex\\b|-encodedcommand|\\-enc\\b|frombase64string|base64\\s+(-d|--decode)|\\beval\\b|curl\\b[^\\n]*\\|\\s*(sh|bash|powershell|pwsh)|wget\\b[^\\n]*\\|\\s*(sh|bash|powershell|pwsh))")]
    private static partial Regex ObfuscatedExecutionPattern();

    [GeneratedRegex("(?i)(\\.ssh|\\.aws|\\.config/gcloud|id_rsa|id_ed25519|/etc/shadow|/etc/passwd|ntuser\\.dat|sam\\b|secrets?\\.(json|xml|yaml|yml|env))")]
    private static partial Regex CredentialAccessPattern();

    [GeneratedRegex("(?i)(\\brm\\b|\\bdel\\b|\\berase\\b|remove-item\\b|rmdir\\b|find\\b[^\\n]*\\s-delete\\b|\\bshred\\b|\\btruncate\\b[^\\n]*\\s-s\\s*0|git\\s+clean\\b[^\\n]*(-f|-d)|format\\s+[a-z]:|mkfs\\b|dd\\s+if=)")]
    private static partial Regex DestructivePattern();

    [GeneratedRegex("(?i)(\\bcp\\b|\\bmv\\b|\\bcopy\\b|\\bmove\\b|\\btouch\\b|\\bmkdir\\b|\\btee\\b|>|\\bwrite-host\\b|set-content\\b|out-file\\b|npm\\s+install|dotnet\\s+build|git\\s+(add|commit|reset|checkout|switch))")]
    private static partial Regex MutationPattern();

    [GeneratedRegex("[\"']([^\"']*(?:/|\\\\|:|\\.\\.)[^\"']*)[\"']")]
    private static partial Regex QuotedPathPattern();

    [GeneratedRegex("(?<![\\w./\\\\-])((?:[A-Za-z]:[\\\\/]|/|\\.)[^\\s;&|<>]+)")]
    private static partial Regex UnquotedPathPattern();
}
