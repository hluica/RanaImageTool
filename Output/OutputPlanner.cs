using RanaImageTool.Models;

namespace RanaImageTool.Output;

public sealed class OutputPlanner : IOutputPlanner
{
    private static readonly OutputPath.FileSystemPathComparer PathComparer = OutputPath.FileSystemPathComparer.Instance;

    public OutputPlan Plan(
        IReadOnlyList<PlanningInput> inputs,
        IReadOnlyList<string> allSourcePaths)
    {
        var normalizedInputs = inputs
            .Select(input => new PlanningInput(
                OutputPath.Normalize(input.SourcePath),
                NormalizeExtension(input.TargetExtension),
                input.AllowInPlace))
            .OrderBy(input => input.SourcePath, StringComparer.Ordinal)
            .ToList();

        var sourcePaths = DistinctPaths(allSourcePaths.Concat(normalizedInputs.Select(input => input.SourcePath)));
        var sourceSet = new HashSet<string>(sourcePaths, PathComparer);
        var reservedTargets = new HashSet<string>(PathComparer);
        var entries = new List<OutputPlanEntry>(normalizedInputs.Count);
        var conflicts = new List<ConflictInfo>();

        foreach (PlanningInput input in normalizedInputs)
        {
            string desired = ComputeDesiredTarget(input);
            bool inPlaceCandidate = input.AllowInPlace && OutputPath.AreSamePath(desired, input.SourcePath);
            if (inPlaceCandidate)
                desired = input.SourcePath;
            bool duplicateSource = entries.Any(entry => OutputPath.AreSamePath(entry.SourcePath, input.SourcePath));
            string? reason = duplicateSource
                ? "Duplicate input source path."
                : CheckConflict(desired, input.SourcePath, inPlaceCandidate, sourcePaths, reservedTargets);

            if (reason is not null)
                conflicts.Add(new ConflictInfo(input.SourcePath, desired, reason));

            bool isInPlace = inPlaceCandidate && OutputPath.AreSamePath(desired, input.SourcePath);
            entries.Add(new OutputPlanEntry(input.SourcePath, desired, desired, isInPlace));
            reservedTargets.Add(desired);
        }

        return new OutputPlan(entries, conflicts);
    }

    public OutputPlan RecheckForCommit(
        IReadOnlyList<OutputPlanEntry> entries,
        IReadOnlyList<string> allSourcePaths)
    {
        var normalizedEntries = entries
            .Select(entry => new OutputPlanEntry(
                OutputPath.Normalize(entry.SourcePath),
                OutputPath.Normalize(entry.DesiredTargetPath),
                OutputPath.Normalize(entry.TargetPath),
                entry.IsInPlace))
            .OrderBy(entry => entry.SourcePath, StringComparer.Ordinal)
            .ToList();

        var sourcePaths = DistinctPaths(allSourcePaths.Concat(normalizedEntries.Select(entry => entry.SourcePath)));
        var reservedTargets = new HashSet<string>(PathComparer);
        var result = new List<OutputPlanEntry>(normalizedEntries.Count);
        var conflicts = new List<ConflictInfo>();

        foreach (OutputPlanEntry entry in normalizedEntries)
        {
            string desired = entry.DesiredTargetPath;
            bool inPlaceCandidate = entry.IsInPlace && OutputPath.AreSamePath(desired, entry.SourcePath);
            if (inPlaceCandidate)
                desired = entry.SourcePath;
            bool duplicateSource = result.Any(previous => OutputPath.AreSamePath(previous.SourcePath, entry.SourcePath));
            string? reason = duplicateSource
                ? "Duplicate input source path."
                : CheckConflict(desired, entry.SourcePath, inPlaceCandidate, sourcePaths, reservedTargets);

            if (reason is not null)
                conflicts.Add(new ConflictInfo(entry.SourcePath, desired, reason));

            bool isInPlace = inPlaceCandidate && OutputPath.AreSamePath(desired, entry.SourcePath);
            result.Add(new OutputPlanEntry(entry.SourcePath, desired, desired, isInPlace));
            reservedTargets.Add(desired);
        }

        return new OutputPlan(result, conflicts);
    }

    private static string ComputeDesiredTarget(PlanningInput input)
    {
        string directory = Path.GetDirectoryName(input.SourcePath)
            ?? throw new InvalidOperationException("The source path has no parent directory.");
        string baseName = Path.GetFileNameWithoutExtension(input.SourcePath);
        return OutputPath.Normalize(Path.Combine(directory, baseName + input.TargetExtension));
    }

    private static string NormalizeExtension(string extension)
    {
        if (string.IsNullOrEmpty(extension))
            throw new ArgumentException("A target extension is required.", nameof(extension));
        return extension[0] == '.' ? extension : "." + extension;
    }

    private static string? CheckConflict(
        string target,
        string source,
        bool inPlace,
        IReadOnlyList<string> allSourcePaths,
        HashSet<string> reservedTargets)
    {
        if (reservedTargets.Contains(target))
            return "Another input in this batch maps to the same target path.";

        int matchingSources = allSourcePaths.Count(sourcePath => OutputPath.AreSamePath(target, sourcePath));
        if (matchingSources > 0)
        {
            bool onlyOwnInPlace = inPlace
                && matchingSources == 1
                && OutputPath.AreSamePath(target, source);
            if (!onlyOwnInPlace)
                return "The target path is an input source path.";
        }

        if (inPlace && matchingSources == 1 && OutputPath.AreSamePath(target, source))
            return null;

        EntryKind kind = OutputPath.GetEntryKind(target);
        return kind switch
        {
            EntryKind.Missing => null,
            EntryKind.Inaccessible => "The existing target path cannot be inspected safely.",
            EntryKind.Directory => "The target path is an existing directory.",
            EntryKind.Link => "The target path is an existing symbolic link or junction.",
            EntryKind.File => "The target path already exists.",
            _ => "The target path conflicts with an existing entry.",
        };
    }

    private static List<string> DistinctPaths(IEnumerable<string> paths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(PathComparer);
        foreach (string path in paths)
        {
            string normalized = OutputPath.Normalize(path);
            if (seen.Add(normalized))
                result.Add(normalized);
        }

        return result;
    }
}
