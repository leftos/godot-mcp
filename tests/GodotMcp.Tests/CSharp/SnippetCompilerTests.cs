using System.Reflection;
using System.Runtime.Loader;
using GodotMcp.Server.CSharp;
using GodotMcp.TestSupport;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using ModelContextProtocol;

namespace GodotMcp.Tests.CSharp;

public sealed class SnippetCompilerTests : IDisposable
{
    private const string GlobalsType = "Fixture.Globals";
    private const string FixtureSource = """
        namespace Fixture;

        public class Globals
        {
            protected int Answer => 42;

            protected string Echo(string s) => s;

            protected void Touch() { }
        }

        internal static class Secrets
        {
            internal static int Hidden => 9;

            private static int Private => 10;

            public static int Peek => Private;
        }
        """;

    private readonly TempDirectory _temp = new();
    private readonly string _fixturePath;

    public SnippetCompilerTests()
    {
        _fixturePath = _temp.Combine("Fixture.dll");
        BuildFixture(_fixturePath);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task AnExpressionReturnsItsValue() => Assert.Equal(43, await RunAsync(CompileOk("Answer + 1")));

    [Fact]
    public async Task StatementsWithReturn() => Assert.Equal("ab", await RunAsync(CompileOk("var x = Echo(\"a\"); return x + \"b\";")));

    [Fact]
    public async Task AStatementBodyWithoutReturnGivesNull() => Assert.Null(await RunAsync(CompileOk("var x = 1;")));

    [Fact]
    public async Task AwaitWorks() => Assert.Equal(42, await RunAsync(CompileOk("await Task.Delay(1); return Answer;")));

    [Fact]
    public async Task AVoidExpressionRunsAsAStatement() => Assert.Null(await RunAsync(CompileOk("Touch()")));

    [Fact]
    public async Task AnInternalMemberOfAReferenceCompilesAndRunsAndAPrivateOneStaysOutOfReach()
    {
        Assert.Equal(9, await RunAsync(CompileOk("Fixture.Secrets.Hidden")));
        Assert.Equal("CS0117", Assert.Single(Compile("Fixture.Secrets.Private").Errors).Id);
    }

    [Fact]
    public void AnInternalMemberOfTheFrameworkIsRefused()
    {
        // The shared framework these tests run on is the one they compile against; String.CreateFromChar(char) is internal in
        // its System.Private.CoreLib, checked by reflection rather than assumed, since the compiler must see it to bind it.
        MethodInfo member = Assert.IsAssignableFrom<MethodInfo>(
            typeof(string).GetMethod("CreateFromChar", BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(char)], null)
        );

        SnippetCompilation compilation = Compile("string.CreateFromChar('a')");

        Assert.False(member.IsPublic);
        Assert.Null(compilation.Assembly);
        SnippetDiagnostic error = Assert.Single(compilation.Errors);
        Assert.Equal("CS0122", error.Id);
        Assert.Equal(1, error.Line);
        Assert.Equal(1, error.Column);
        Assert.Contains("is inaccessible due to its protection level", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "; reach it through Get, Set or Call instead, which take private and internal members by name",
            error.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task PublicFrameworkMembersStayInReach()
    {
        const string code =
            "var numbers = new List<int> { 1, 2 }.Select(n => n.ToString()).ToList();\n"
            + "return Path.Combine(string.Join(\",\", numbers), \"tail\");";

        Assert.Equal(Path.Combine("1,2", "tail"), await RunAsync(CompileOk(code, "System.IO")));
    }

    [Fact]
    public void WithAccessChecksAnInaccessibleMemberPointsToGetSetAndCall()
    {
        SnippetRequest request = new("Fixture.Secrets.Hidden", GlobalsType, ServerFramework, [_fixturePath], []);

        SnippetDiagnostic error = Assert.Single(SnippetCompiler.Compile(request, ignoreAccessChecks: false).Errors);

        Assert.Equal("CS0122", error.Id);
        Assert.EndsWith(
            "is inaccessible due to its protection level; reach it through Get, Set or Call instead, which take private and internal "
                + "members by name",
            error.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void ASuccessfulCompileCarriesAPortablePdb()
    {
        SnippetCompilation compilation = Compile("Answer + 1");

        Assert.NotNull(compilation.Assembly);
        Assert.NotEmpty(Assert.IsType<byte[]>(compilation.Pdb));
    }

    [Fact]
    public void AGarbageDllIsNotManaged()
    {
        string garbage = _temp.Combine("garbage.dll");
        File.WriteAllText(garbage, "not a portable executable");

        Assert.False(SnippetCompiler.IsManaged(garbage));
        Assert.True(SnippetCompiler.IsManaged(typeof(object).Assembly.Location));
    }

    [Fact]
    public void ACompileErrorIsOnTheSnippetsOwnLine()
    {
        SnippetCompilation compilation = Compile("var x = 1;\nreturn y;");

        Assert.Null(compilation.Assembly);
        SnippetDiagnostic error = Assert.Single(compilation.Errors);
        Assert.Equal("CS0103", error.Id);
        Assert.Equal(2, error.Line);
        Assert.Equal(8, error.Column);
    }

    [Fact]
    public void AMissingGlobalsTypeIsNamed()
    {
        SnippetCompilation compilation = SnippetCompiler.Compile(new SnippetRequest("1", "Fixture.Nope", ServerFramework, [_fixturePath], []));

        Assert.Null(compilation.Assembly);
        SnippetDiagnostic error = Assert.Single(compilation.Errors);
        Assert.Equal("the globals type 'Fixture.Nope' is not in the references", error.Message);
        Assert.Equal(0, error.Line);
    }

    [Fact]
    public void ABadUsingIsRefused()
    {
        McpException refusal = Assert.Throws<McpException>(() => Compile("1", "System.Text", "not a namespace"));

        Assert.Equal(RefusedUsing("not a namespace"), refusal.Message);
    }

    [Theory]
    [InlineData("A = X; using B")]
    [InlineData("static System.Math")]
    [InlineData("A = B; class C {}")]
    [InlineData("A =\nSystem.Text")]
    [InlineData("A = /* c */ System.Text")]
    [InlineData("= System.Text")]
    [InlineData("A =")]
    public void AUsingThatIsNeitherANamespaceNorAnAliasIsRefused(string entry)
    {
        McpException refusal = Assert.Throws<McpException>(() => Compile("1", "System.Text", entry));

        Assert.Equal(RefusedUsing(entry), refusal.Message);
    }

    [Fact]
    public async Task AnAliasPicksOneOfTwoTypesThatShareAName() =>
        Assert.Equal(
            "System.Timers.Timer",
            await RunAsync(CompileOk("typeof(Timer).FullName", "System.Threading", "System.Timers", "Timer = System.Timers.Timer"))
        );

    [Fact]
    public async Task AnAliasNamesAGenericType() =>
        Assert.Equal(0, await RunAsync(CompileOk("new Names().Count", "Names = System.Collections.Generic.List<string>")));

    [Fact]
    public async Task AnAliasNeedsNoSpaces() =>
        Assert.Equal("a", await RunAsync(CompileOk("new T(\"a\").ToString()", "T=System.Text.StringBuilder")));

    [Fact]
    public void AnAliasOfAMissingTypeIsACompileError() => Assert.Equal("CS0234", Assert.Single(Compile("1", "A = System.Nope").Errors).Id);

    private static string RefusedUsing(string entry) =>
        $"usings[1] '{entry}' is neither a namespace name nor an alias such as \"Timer = System.Timers.Timer\"";

    [Fact]
    public async Task AUsingIsHonoured() => Assert.Equal("a", await RunAsync(CompileOk("new StringBuilder(\"a\").ToString()", "System.Text")));

    [Fact]
    public async Task TwoCompilationsLoadSideBySide()
    {
        byte[] first = CompileOk("Answer");
        byte[] second = CompileOk("Echo(\"two\")");
        AssemblyLoadContext firstContext = NewContext();
        AssemblyLoadContext secondContext = NewContext();
        try
        {
            Assembly firstAssembly = firstContext.LoadFromStream(new MemoryStream(first));
            Assembly secondAssembly = secondContext.LoadFromStream(new MemoryStream(second));

            Assert.NotEqual(firstAssembly.GetName().Name, secondAssembly.GetName().Name);
            Assert.Equal(42, await InvokeAsync(firstAssembly));
            Assert.Equal("two", await InvokeAsync(secondAssembly));
        }
        finally
        {
            firstContext.Unload();
            secondContext.Unload();
        }
    }

    [Fact]
    public void TheFrameworkComesFromTheGivenFolder()
    {
        string framework = _temp.Combine("framework");
        Directory.CreateDirectory(framework);
        foreach (string name in (string[])["System.Private.CoreLib", "System.Runtime", "System.Linq", "System.Collections"])
        {
            File.Copy(Path.Combine(ServerFramework, name + ".dll"), Path.Combine(framework, name + ".dll"));
        }

        BuildLibrary(
            Path.Combine(framework, "Marker.dll"),
            "Marker",
            "namespace Marker; public static class Stamp { public static int Value => 7; }"
        );
        const string code = "Marker.Stamp.Value";

        SnippetCompilation fromFolder = SnippetCompiler.Compile(new SnippetRequest(code, GlobalsType, framework, [_fixturePath], []));
        SnippetCompilation fromServer = Compile(code);

        Assert.Empty(fromFolder.Errors);
        Assert.Equal("CS0103", Assert.Single(fromServer.Errors).Id);
    }

    /// <summary>The folder of the runtime these tests run on, which stands in for a game's.</summary>
    internal static string ServerFramework => Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    private static void BuildFixture(string path) => BuildLibrary(path, "Fixture", FixtureSource);

    /// <summary>Compiles <paramref name="source"/> into the assembly <paramref name="name"/> at <paramref name="path"/>.</summary>
    internal static void BuildLibrary(string path, string name, string source)
    {
        var compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            SnippetCompiler.FrameworkIn(ServerFramework),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)
        );
        EmitResult result = compilation.Emit(path);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
    }

    private SnippetCompilation Compile(string code, params string[] usings) =>
        SnippetCompiler.Compile(new SnippetRequest(code, GlobalsType, ServerFramework, [_fixturePath], usings));

    private byte[] CompileOk(string code, params string[] usings)
    {
        SnippetCompilation compilation = Compile(code, usings);
        Assert.Empty(compilation.Errors);
        return Assert.IsType<byte[]>(compilation.Assembly);
    }

    private AssemblyLoadContext NewContext()
    {
        AssemblyLoadContext context = new("snippet-test", isCollectible: true);
        // A stream, not the path, so the context never locks the fixture dll the temp folder deletes.
        context.Resolving += (loader, name) =>
            name.Name == "Fixture" ? loader.LoadFromStream(new MemoryStream(File.ReadAllBytes(_fixturePath))) : null;
        return context;
    }

    private async Task<object?> RunAsync(byte[] assembly)
    {
        AssemblyLoadContext context = NewContext();
        try
        {
            return await InvokeAsync(context.LoadFromStream(new MemoryStream(assembly)));
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task<object?> InvokeAsync(Assembly assembly)
    {
        Type type = assembly.GetType(SnippetCompiler.ClassName, throwOnError: true)!;
        object instance = Activator.CreateInstance(type)!;
        MethodInfo run = type.GetMethod(SnippetCompiler.MethodName)!;
        return await (Task<object?>)run.Invoke(instance, null)!;
    }
}
