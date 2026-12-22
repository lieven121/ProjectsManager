using ProjectsManager.Core;

namespace ProjectsManager.Tests;

public class ClaudeSessionServiceTests
{
    [Theory]
    [InlineData(@"D:\Projects\Personal\ProjectsManager", "D--Projects-Personal-ProjectsManager")]
    [InlineData(@"D:\Projects\Globex\Planner\", "D--Projects-Globex-Planner")]
    [InlineData(@"C:\Users\me\my.app", "C--Users-me-my-app")]
    public void Encodes_paths_like_claude_code(string path, string expected) =>
        Assert.Equal(expected, ClaudeSessionService.EncodePath(path));

    [Fact]
    public void Uses_ai_title_and_counts_typed_prompts()
    {
        string[] lines =
        [
            """{"type":"mode","mode":"normal","sessionId":"s1"}""",
            """{"type":"user","message":{"role":"user","content":"<command-name>/model</command-name>"},"gitBranch":"main"}""",
            """{"type":"user","message":{"role":"user","content":"why is there both an api and an api.old?"},"gitBranch":"main"}""",
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"Because..."}]}}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","content":"ok"}]}}""",
            """{"type":"ai-title","aiTitle":"Api and api.old directories","sessionId":"s1"}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"remove api.old"}]},"gitBranch":"cleanup"}""",
            """{"type":"user","isSidechain":true,"message":{"role":"user","content":"sub agent prompt"}}""",
            """{"type":"user","message":{"role":"user","content":"half a li""",
        ];

        var s = ClaudeSessionService.Parse("s1", new DateTime(2026, 12, 11), lines);

        Assert.Equal("Api and api.old directories", s.Title);
        Assert.Equal("remove api.old", s.LastPrompt);
        Assert.Equal(2, s.Prompts);
        Assert.Equal("cleanup", s.Branch);
    }

    [Fact]
    public void Falls_back_to_first_prompt_and_lists_newest_first()
    {
        using var t = new TempDir();
        var old = ClaudeSessionService.ProjectsRoot;
        ClaudeSessionService.ProjectsRoot = t.Path;
        try
        {
            var dir = t.Dir("D--Work-App");
            File.WriteAllText(Path.Combine(dir, "a.jsonl"), """{"type":"user","message":{"role":"user","content":"first   prompt\nwith newline"}}""");
            File.WriteAllText(Path.Combine(dir, "b.jsonl"), """{"type":"custom-title","customTitle":"Named session"}""");
            File.WriteAllText(Path.Combine(dir, "agent-x.jsonl"), "{}");
            File.SetLastWriteTime(Path.Combine(dir, "a.jsonl"), DateTime.Now.AddHours(-2));

            var list = ClaudeSessionService.List(@"D:\Work\App");

            Assert.Equal(["b", "a"], list.Select(s => s.Id));
            Assert.Equal("Named session", list[0].Title);
            Assert.Equal("first prompt with newline", list[1].Title);
            Assert.Equal(2, ClaudeSessionService.Count(@"D:\Work\App"));
        }
        finally
        {
            ClaudeSessionService.ProjectsRoot = old;
        }
    }
}
