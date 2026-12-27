using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Core.Bridge;

/// <summary>
/// Where the Bridge keeps the empty project that takes the place of the last model when doc_close closes it (<see cref="ClosePlan"/>):
/// below the runs, the only place where a Revit of the gateway may save.
/// </summary>
internal static class EmptyProjects
{
    private static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    /// <summary>The folder, with the files of earlier Revits deleted, unless somebody has saved something in one.</summary>
    public static string Folder(AgentPaths paths)
    {
        var folder = Path.Combine(paths.RunsDir, "helper");
        try
        {
            if (Directory.Exists(folder))
            {
                foreach (var old in new DirectoryInfo(folder).EnumerateFiles(ClosePlan.HelperPrefix + "*").Where(f => ClosePlan.IsUntouched(f.LastWriteTimeUtc) && DateTime.UtcNow - f.CreationTimeUtc > Kept))
                {
                    try
                    {
                        old.Delete();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Revit still has it open.
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Old files are no reason not to close a model.
        }

        return folder;
    }
}
