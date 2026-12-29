using System.Text.RegularExpressions;

namespace Artas.Core.Models;

public sealed record MultipartGgufPlan(string PrimaryPath, int PartCount)
{
    private static readonly Regex ShardPattern = new(@"-(\d{5})-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public IEnumerable<string> EnumerateExpectedPaths()
    {
        var directory = Path.GetDirectoryName(PrimaryPath);
        var name = Path.GetFileName(PrimaryPath);
        var match = ShardPattern.Match(name);
        var prefix = match.Success ? name[..match.Index] : name;
        var extension = match.Success ? name[(match.Index + match.Length - ".gguf".Length)..] : ".gguf";
        for (var index = 1; index <= PartCount; index++)
        {
            var expectedName = prefix + "-" + index.ToString("D5", System.Globalization.CultureInfo.InvariantCulture) + "-of-" + PartCount.ToString("D5", System.Globalization.CultureInfo.InvariantCulture) + extension;
            yield return string.IsNullOrEmpty(directory) ? expectedName : Path.Combine(directory, expectedName);
        }
    }

    public IReadOnlyList<string> MissingPartPaths() => EnumerateExpectedPaths().Where(path => !File.Exists(path)).ToArray();

    public bool IsComplete() => EnumerateExpectedPaths().All(File.Exists);

    public static bool HasShardSuffix(string path) => ShardPattern.IsMatch(Path.GetFileName(path));

    public static bool TryCreate(string path, out MultipartGgufPlan? plan)
    {
        plan = null;
        var match = ShardPattern.Match(Path.GetFileName(path));
        if (!match.Success
            || !int.TryParse(match.Groups[1].Value, out var index)
            || !int.TryParse(match.Groups[2].Value, out var count)
            || count is < 2 or > 99
            || index != 1)
        {
            return false;
        }

        plan = new MultipartGgufPlan(path, count);
        return true;
    }
}
