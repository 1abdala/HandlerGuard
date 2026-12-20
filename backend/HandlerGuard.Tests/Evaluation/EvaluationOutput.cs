namespace HandlerGuard.Tests.Evaluation;

/// <summary>
/// Where the benchmarks write their reports: artifacts/test-output/evaluation in the repository (ignored by git), or
/// HG_EVAL_OUT. Never docs/evaluation: running the tests must not replace the published results.
/// </summary>
internal static class EvaluationOutput
{
    public static string Directory => Environment.GetEnvironmentVariable("HG_EVAL_OUT") is { Length: > 0 } custom
        ? custom
        : Path.Combine(RepositoryRoot(), "artifacts", "test-output", "evaluation");

    public static string CreateDirectory() => System.IO.Directory.CreateDirectory(Directory).FullName;

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "backend", "HandlerGuard.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? Path.GetTempPath();
    }
}
