using EfPlanInspector.Agent;

namespace EfPlanInspector.Agent.Tests;

public class FrameTests
{
    [Theory]
    [InlineData("QueryLab.Repository`1+<ListAsync>d__2", "MoveNext", "QueryLab.Repository.ListAsync")]
    [InlineData("QueryLab.Scenarios+<AsyncQuery>d__7", "MoveNext", "QueryLab.Scenarios.AsyncQuery")]
    [InlineData("QueryLab.Scenarios", "SyncQuery", "QueryLab.Scenarios.SyncQuery")]
    [InlineData("QueryLab.Program+<>c", "<Serve>b__3_1", "QueryLab.Program.Serve")]
    [InlineData("QueryLab.Program+<>c+<<Serve>b__3_1>d", "MoveNext", "QueryLab.Program.Serve")]
    [InlineData("QueryLab.Program+<>c__DisplayClass2_0", "<Main>b__0", "QueryLab.Program.Main")]
    [InlineData("QueryLab.Program", "<Main>g__Local|0_0", "QueryLab.Program.Main.Local")]
    [InlineData("QueryLab.Repository`1+<ListAsync>d__2[[QueryLab.Item, QueryLab, Version=1.0.0.0]]", "MoveNext", "QueryLab.Repository.ListAsync")]
    [InlineData(null, "Main", "Main")]
    public void Cleans_compiler_generated_names(string? type, string method, string expected)
    {
        Assert.Equal(expected, FrameNames.Clean(type, method));
    }

    [Fact]
    public void User_files_sit_under_the_project_root()
    {
        var root = CallSiteResolver.NormalizeRoot("/work/app");
        Assert.True(CallSiteResolver.IsUserFile("/work/app/Program.cs", root));
        Assert.True(CallSiteResolver.IsUserFile("/work/app/src/Data/Repository.cs", root));
        Assert.False(CallSiteResolver.IsUserFile("/work/other/Program.cs", root));
        Assert.False(CallSiteResolver.IsUserFile("/work/application/Program.cs", root));
    }

    [Fact]
    public void Obj_and_bin_folders_are_not_user_code()
    {
        var root = CallSiteResolver.NormalizeRoot("/work/app");
        Assert.False(CallSiteResolver.IsUserFile("/work/app/obj/Debug/net10.0/Generated.cs", root));
        Assert.False(CallSiteResolver.IsUserFile("/work/app/src/bin/Release/Thing.cs", root));
        Assert.True(CallSiteResolver.IsUserFile("/work/app/binary/Thing.cs", root));
        Assert.True(CallSiteResolver.IsUserFile("/work/app/objects/Thing.cs", root));
    }

    [Fact]
    public void Without_a_root_any_file_outside_obj_and_bin_counts()
    {
        Assert.True(CallSiteResolver.IsUserFile("/somewhere/Program.cs", null));
        Assert.False(CallSiteResolver.IsUserFile("/somewhere/obj/X.cs", null));
    }

    [Fact]
    public void Resolver_finds_this_test_method_and_caches_it()
    {
        var root = Path.GetDirectoryName(ThisFile())!;
        var resolver = new CallSiteResolver(root);
        var captures = new List<IReadOnlyList<UserFrame>>();
        for (var i = 0; i < 2; i++)
            captures.Add(CaptureHere(resolver));
        var (first, second) = (captures[0], captures[1]);

        Assert.NotEmpty(first);
        Assert.Equal("EfPlanInspector.Agent.Tests.FrameTests.CaptureHere", first[0].Method);
        Assert.EndsWith("FrameTests.cs", first[0].File);
        Assert.Equal(first.Select(f => (f.Method, f.Line)), second.Select(f => (f.Method, f.Line)));
        Assert.Contains(first, f => f.Method == "EfPlanInspector.Agent.Tests.FrameTests.Resolver_finds_this_test_method_and_caches_it");
    }

    [Fact]
    public async Task Resolver_cleans_async_frames()
    {
        var resolver = new CallSiteResolver(Path.GetDirectoryName(ThisFile()));
        await Task.Yield();
        var frames = CaptureHere(resolver);
        Assert.Contains(frames, f => f.Method == "EfPlanInspector.Agent.Tests.FrameTests.Resolver_cleans_async_frames");
    }

    private static IReadOnlyList<UserFrame> CaptureHere(CallSiteResolver resolver) => resolver.Capture();

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
