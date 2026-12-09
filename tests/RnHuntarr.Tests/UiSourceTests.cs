namespace RnHuntarr.Tests;

/// <summary>S28: SEC-06 as a guard on the UI source: server and user data is only ever rendered as text.</summary>
public sealed class UiSourceTests
{
    private static string UiSource()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "ui", "src"))) return Path.Combine(dir.FullName, "ui", "src");
        throw new DirectoryNotFoundException("ui/src not found above the test output.");
    }

    [Fact]
    public void The_ui_never_renders_html_from_strings()
    {
        var offenders = Directory.EnumerateFiles(UiSource(), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".svelte") || f.EndsWith(".ts"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => x.line.Contains("{@html") || x.line.Contains("innerHTML") || x.line.Contains("outerHTML")
                || x.line.Contains("insertAdjacentHTML") || x.line.Contains("document.write"))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();
        Assert.Empty(offenders);
    }
}
