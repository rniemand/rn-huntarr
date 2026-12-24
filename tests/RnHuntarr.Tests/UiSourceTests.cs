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

    [Fact] // UI-76: browsers leave these out over plain http
    public void The_ui_starts_and_copies_over_plain_http()
    {
        var offenders = Directory.EnumerateFiles(UiSource(), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".svelte") || f.EndsWith(".ts")) && !f.EndsWith(".test.ts"))
            .Where(f => File.ReadAllText(f) is var text && (text.Contains("crypto.randomUUID(") || text.Contains("crypto.subtle") || text.Contains("navigator.clipboard") && Path.GetFileName(f) != "toast.svelte.ts"))
            .Select(Path.GetFileName);
        Assert.Empty(offenders);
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
