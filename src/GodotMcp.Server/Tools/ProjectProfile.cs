using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GodotMcp.Server.Session;
using ModelContextProtocol;

namespace GodotMcp.Server.Tools;

/// <summary>What run_project launches once the profile is merged: the request, and the session name (null for the default).</summary>
internal sealed record ProfileLaunch(LaunchRequest Request, string? Session);

/// <summary>
/// The values the top level of godot-mcp.json or one of its presets sets: null, or empty for the argument lists, the
/// environment and the project settings, where it sets none. <see cref="Session"/> and <see cref="Description"/> are only ever
/// set by a preset.
/// </summary>
internal sealed record ProfileValues(
    string? Scene,
    IReadOnlyList<string> UserArgs,
    IReadOnlyList<string> EngineArgs,
    string? Resolution,
    bool? Quiet,
    bool? Audible,
    string? Session,
    string? Description,
    IReadOnlyDictionary<string, string> Env,
    IReadOnlyDictionary<string, JsonElement> ProjectSettings
)
{
    /// <summary>Values that set nothing.</summary>
    public static readonly ProfileValues None = new(
        null,
        [],
        [],
        null,
        null,
        null,
        null,
        null,
        new Dictionary<string, string>(),
        new Dictionary<string, JsonElement>()
    );

    /// <summary>The <c>userData</c> it sets; null where it sets none.</summary>
    public UserDataChoice? UserData { get; init; }
}

/// <summary>
/// A <c>userData</c> value: the real <c>user://</c> (<see cref="Scratch"/> false), a scratch one, or a scratch one seeded from
/// <see cref="Seed"/>, a folder as written, relative to the project.
/// </summary>
internal sealed record UserDataChoice(bool Scratch, string? Seed)
{
    /// <summary>The real <c>user://</c>, the default.</summary>
    public static readonly UserDataChoice Real = new(false, null);

    /// <summary>
    /// Reads <c>"real"</c>, <c>"scratch"</c> or <c>{"seed": "&lt;folder&gt;"}</c>, a non-empty string; anything else is refused by
    /// <paramref name="refuse"/> with the problem, which ends without a period.
    /// </summary>
    public static UserDataChoice Parse(JsonElement value, Func<string, McpException> refuse) =>
        value.ValueKind switch
        {
            JsonValueKind.String when value.GetString() == "real" => Real,
            JsonValueKind.String when value.GetString() == "scratch" => new(true, null),
            JsonValueKind.Object when SeedOf(value) is { } seed => new(true, seed),
            _ => throw refuse($"userData must be \"real\", \"scratch\" or {{\"seed\": \"<folder in the project>\"}}, not {value.GetRawText()}"),
        };

    /// <summary>The seed of an object holding only a non-empty string <c>seed</c>; null for any other object.</summary>
    private static string? SeedOf(JsonElement value)
    {
        JsonProperty[] properties = [.. value.EnumerateObject()];
        return properties is [{ Name: "seed", Value.ValueKind: JsonValueKind.String } only] && only.Value.GetString() is { Length: > 0 } seed
            ? seed
            : null;
    }
}

/// <summary>
/// A project's launch profile, the optional <c>godot-mcp.json</c> beside <c>project.godot</c>: top-level defaults for every
/// run_project on the folder, and named presets that layer over them. The file may carry <c>//</c> and <c>/* */</c> comments and
/// a trailing comma after the last item of an object or array. Parsing is otherwise strict: an unknown key, a value of the
/// wrong type or a malformed resolution refuses the whole file.
/// </summary>
internal sealed partial class ProjectProfile
{
    /// <summary>The profile's file name, in the project folder.</summary>
    public const string FileName = "godot-mcp.json";

    private const string TopLevel = "top level";
    private const string PrepWrapperKey = "prepWrapper";
    private const string PrepKey = "prep";
    private const string ScratchKey = "scratch";
    private const string ProcessesKey = "processes";
    private const string UserDataKey = "userData";
    private const string GodotKey = "godot";
    private static readonly string[] TopLevelKeys =
    [
        "scene",
        "userArgs",
        "engineArgs",
        "resolution",
        "quiet",
        "audible",
        "env",
        "projectSettings",
        UserDataKey,
        "presets",
        PrepWrapperKey,
        ScratchKey,
        ProcessesKey,
        GodotKey,
    ];
    private static readonly string[] PresetKeys =
    [
        "scene",
        "userArgs",
        "engineArgs",
        "resolution",
        "quiet",
        "audible",
        "env",
        "projectSettings",
        UserDataKey,
        "session",
        "description",
    ];
    private static readonly string[] ScratchKeys =
    [
        "folder",
        "userArgs",
        "engineArgs",
        "pace",
        "ceilings",
        "memoryCeilings",
        "setup",
        "known",
        "patterns",
        WarningsKey,
        ExpectKey,
        ExpectForKey,
        "parallel",
        UserDataKey,
    ];
    private const string ExpectKey = "expect";
    private const string ExpectForKey = "expectFor";
    private const string WarningsKey = "warnings";
    private const string WarningsRed = "red";
    private static readonly string[] ProcessKeys = ["command", "cwd", "env", "ready", "description", PrepKey];

    private static readonly string[] CeilingModeKeys = [HeadlessKey, WindowedKey];
    private const string HeadlessKey = "headless";
    private const string WindowedKey = "windowed";
    private static readonly string[] ReadyKeys = ["output", "timeoutMs"];
    private const string StepsKey = "steps";
    private const string TimeScaleKey = "timeScale";
    private static readonly string[] StepPaceKeys = ["seconds", "reason"];
    private const string OptionalKey = "optional";
    private const string GuardKey = "guard";
    private static readonly string[] StepPaceObjectKeys = [.. StepPaceKeys, OptionalKey, GuardKey];
    private const string ExitHoldKey = "exitHold";
    private static readonly string[] PaceKeys = [.. StepPaceKeys, StepsKey, TimeScaleKey, ExitHoldKey, GuardKey];

    /// <summary>
    /// The seconds a pace's "guard" must be above: the default hang guard of an until step (<see cref="ScratchRun.UntilHangGuard"/>).
    /// </summary>
    private static readonly int MinGuardSeconds = (int)ScratchRun.UntilHangGuard.TotalSeconds;

    /// <summary>The most seconds a pace's "guard" may be.</summary>
    private const int MaxGuardSeconds = 120;
    private static readonly string[] PatternKeys = ["pattern", "reason"];
    private const string AlwaysKey = "always";
    private static readonly string[] SetupObjectKeys = [AlwaysKey, StepsKey];

    /// <summary>What a <c>scratch.setup</c> entry may be, for the refusals that say what one is.</summary>
    private const string SetupStepShape = "a setup step is a whole number from 0 up, or a non-empty string naming it";

    private readonly ProfileValues _defaults;
    private readonly IReadOnlyDictionary<string, ProfileValues> _presets;

    private ProjectProfile(
        string projectDir,
        bool exists,
        ProfileValues defaults,
        IReadOnlyDictionary<string, ProfileValues> presets,
        IReadOnlyList<string>? prepWrapper
    )
    {
        ProjectDir = projectDir;
        FilePath = Path.Combine(projectDir, FileName);
        Exists = exists;
        _defaults = defaults;
        _presets = presets;
        PrepWrapper = prepWrapper;
    }

    /// <summary>The project folder the profile belongs to; merged requests launch it.</summary>
    public string ProjectDir { get; }

    /// <summary>Where the profile's file is, or would be.</summary>
    public string FilePath { get; }

    /// <summary>Whether the file exists.</summary>
    public bool Exists { get; }

    /// <summary>
    /// The top-level <c>prepWrapper</c>: the program and arguments the launch prep runs its build and its import through;
    /// null when the file sets none.
    /// </summary>
    public IReadOnlyList<string>? PrepWrapper { get; }

    /// <summary>The top-level <c>userArgs</c>: the user arguments every run_project on the folder starts with.</summary>
    public IReadOnlyList<string> UserArgs => _defaults.UserArgs;

    /// <summary>The <c>scratch</c> section, how run_scratches finds and judges the project's scratch scenes; null when the file has none.</summary>
    public ScratchProfile? Scratch { get; private init; }

    /// <summary>
    /// The <c>processes</c> section, the programs beside the game that run_process starts by name, keyed by their name in
    /// file order; empty when the file has none.
    /// </summary>
    public IReadOnlyDictionary<string, ProcessProfile> Processes { get; private init; } = new Dictionary<string, ProcessProfile>();

    /// <summary>The profile of a folder with no godot-mcp.json: it sets nothing and has no presets.</summary>
    public static ProjectProfile Empty(string projectDir) =>
        new(projectDir, false, ProfileValues.None, new Dictionary<string, ProfileValues>(), prepWrapper: null);

    /// <summary>Reads and checks the folder's godot-mcp.json.</summary>
    /// <param name="projectDir">The normalised project folder.</param>
    /// <returns>The profile; an empty one when the folder has no godot-mcp.json.</returns>
    /// <exception cref="McpException">The file is not valid JSON or breaks the schema.</exception>
    public static ProjectProfile Load(string projectDir)
    {
        string path = Path.Combine(projectDir, FileName);
        if (!File.Exists(path))
        {
            return Empty(projectDir);
        }

        using JsonDocument document = Parse(File.ReadAllText(path), path);
        Place top = new(path, TopLevel);
        Dictionary<string, JsonElement> keys = Keys(document.RootElement, TopLevelKeys, top);
        ProfileValues defaults = ReadValues(keys, top, session: null, description: null);
        // Only refused here when malformed, as every key is; a launch reads the version through LoadGodot.
        _ = GodotOf(keys, top);
        return new ProjectProfile(projectDir, true, defaults, ReadPresets(keys, top), ReadPrepWrapper(keys, top))
        {
            Scratch = ReadScratch(keys, top),
            Processes = ReadProcesses(keys, top, projectDir),
        };
    }

    /// <summary>
    /// The folder's godot-mcp.json <c>godot</c> alone, for a launch that takes nothing else from the file: a fault in any other key is
    /// left for <see cref="Load"/> to refuse.
    /// </summary>
    /// <param name="projectDir">The normalised project folder.</param>
    /// <returns>The version; null when there is no file or it sets none.</returns>
    /// <exception cref="McpException">The file is not a JSON object, or its <c>godot</c> is malformed or there twice.</exception>
    public static MajorMinor? LoadGodot(string projectDir)
    {
        string path = Path.Combine(projectDir, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        using JsonDocument document = Parse(File.ReadAllText(path), path);
        Place top = new(path, TopLevel);
        Dictionary<string, JsonElement> keys = new(StringComparer.Ordinal);
        foreach (JsonProperty property in ExpectObject(document.RootElement, top).EnumerateObject().Where(property => property.Name == GodotKey))
        {
            AddOnce(keys, property, top);
        }

        return GodotOf(keys, top);
    }

    private static MajorMinor? GodotOf(Dictionary<string, JsonElement> keys, Place top) =>
        keys.TryGetValue(GodotKey, out JsonElement godot) ? EngineRequirement.ParseKey(godot, problem => Refused(top, problem)) : null;

    /// <summary>
    /// Layers the top level, then <paramref name="options"/>' preset, then the explicit arguments: scene, resolution, quiet and
    /// audible are replaced by each later layer, the argument lists append in that order, the environment and the project
    /// settings layer per name, and the resolution becomes <c>--resolution WxH</c> ahead of every engine argument, so an explicit
    /// one wins.
    /// </summary>
    /// <returns>The request to launch, and the session name: options' session, else the preset's, else null for the default.</returns>
    /// <exception cref="McpException">
    /// The preset is not in the file, or there is no file; or options' prepare is invalid; or options' mute is false on a quiet
    /// run; or options' audible is true on a run that is not quiet, with mute true or with record; or options' env names a variable
    /// that cannot be set; or options' projectSettings names a setting the bridge sets or holds a value override.cfg cannot.
    /// </exception>
    public ProfileLaunch Merge(string? scene, IReadOnlyList<string> userArgs, IReadOnlyList<string> engineArgs, RunOptions options)
    {
        ProfileValues preset = PresetFor(options.Preset);
        bool quiet = QuietFor(preset, options.Quiet);
        bool audible = AudibleFor(preset, options, quiet);
        if (options.Env is not null)
        {
            CheckEnvironment(options.Env, "options.env", problem => new McpException(problem + "."));
        }

        Dictionary<string, string> env = EnvironmentFor(preset, options.Env);
        LaunchRequest request = new(
            ProjectDir,
            SceneFor(preset, scene),
            EngineArgsFor(preset, engineArgs),
            [.. _defaults.UserArgs, .. preset.UserArgs, .. userArgs],
            quiet,
            options.ShutOutRealGamepads,
            options.ShouldPrepare()
        )
        {
            Record = options.Record ?? false,
            DropIdle = options.DropIdle ?? false,
            Mute = options.MuteFor(quiet, audible),
            Audible = audible,
            RepickHover = options.RepickHover ?? true,
            Env = env,
            ProjectSettings = ProjectSettingsFor(preset, options.ProjectSettings),
            ScratchUserData = ScratchUserDataFor(preset, options.UserData, env),
        };
        return new ProfileLaunch(request, options.Session ?? preset.Session);
    }

    /// <summary>
    /// The run's scratch <c>user://</c>: options' userData, else the preset's, else the top level's, real when all three leave it
    /// out; null for the real one. A scratch one is refused on macOS and when the run's env sets the variable it would set
    /// (<see cref="GodotCommandLine.UserDataRefusal"/>), and its seed when it is not a folder inside the project.
    /// </summary>
    /// <exception cref="McpException">options' userData is not a userData value, or the scratch one is refused.</exception>
    private ScratchUserDataRequest? ScratchUserDataFor(ProfileValues preset, JsonElement? given, IReadOnlyDictionary<string, string> env)
    {
        UserDataChoice? call = given is { ValueKind: not JsonValueKind.Null } value
            ? UserDataChoice.Parse(value, problem => new McpException(problem + "."))
            : null;
        UserDataChoice choice = call ?? preset.UserData ?? _defaults.UserData ?? UserDataChoice.Real;
        return Resolve(choice, env);
    }

    /// <summary>
    /// The scratch <c>user://</c> of a run_scratches run: options.userData, else the scratch section's, else the top level's, real
    /// when all three leave it out; null for the real one. Refused on macOS, and a seed that is not a folder inside the project.
    /// </summary>
    /// <exception cref="McpException">options' userData is not a userData value, or the scratch one is refused.</exception>
    internal ScratchUserDataRequest? ScratchRunUserData(JsonElement? given)
    {
        UserDataChoice? call = given is { ValueKind: not JsonValueKind.Null } value
            ? UserDataChoice.Parse(value, problem => new McpException("options." + problem + "."))
            : null;
        UserDataChoice choice = call ?? Scratch?.UserData ?? _defaults.UserData ?? UserDataChoice.Real;
        return Resolve(choice, ReadOnlyDictionary<string, string>.Empty);
    }

    /// <summary>
    /// A choice resolved into the request a launch carries: null for the real <c>user://</c>, a scratch one refused on macOS and
    /// with an <paramref name="env"/> that sets the variable it would set, and its seed checked against the project.
    /// </summary>
    /// <exception cref="McpException">A scratch one is refused on macOS or by the env, or its seed is not a folder in the project.</exception>
    private ScratchUserDataRequest? Resolve(UserDataChoice choice, IReadOnlyDictionary<string, string> env)
    {
        if (!choice.Scratch)
        {
            return null;
        }

        if (GodotCommandLine.UserDataRefusal(env) is { } refusal)
        {
            throw new McpException(refusal);
        }

        return new ScratchUserDataRequest(choice.Seed is { } seed ? SeedFolder(seed) : null);
    }

    /// <summary>
    /// A seed resolved against the project folder; refused when it is not a folder inside it (the folder itself included), when
    /// it is <c>.godot</c> or under it, which holds the scratch folder the seed is copied into, and when it is itself a link.
    /// </summary>
    /// <exception cref="McpException">The seed leaves the project, is the project folder or under .godot, is a link, or is not a folder.</exception>
    private string SeedFolder(string seed)
    {
        string resolved = Path.GetFullPath(Path.Combine(ProjectDir, seed));
        string folder = ProjectPaths.Normalise(ProjectDir);
        string relative = Path.GetRelativePath(folder, resolved);
        if (Path.IsPathRooted(seed) || !IsInsideFolder(folder, resolved) || relative == "." || IsUnderGodotFolder(relative))
        {
            throw new McpException($"userData.seed must be a folder inside the project and outside .godot, not {seed}.");
        }

        if (new DirectoryInfo(resolved).LinkTarget is not null)
        {
            throw new McpException($"userData.seed names {seed}, which is a link; name a real folder.");
        }

        return Directory.Exists(resolved) ? resolved : throw new McpException($"userData.seed names {seed}, which is not a folder.");
    }

    /// <summary>Whether a path relative to the project is its <c>.godot</c> folder or under it; case-insensitive on Windows.</summary>
    private static bool IsUnderGodotFolder(string relative)
    {
        string first = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], 2)[0];
        return string.Equals(first, ".godot", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>
    /// Lays the top level's <c>env</c>, then the preset's, then the call's over one another, per variable; names that differ only in
    /// case are one variable here, as a process's environment holds them on Windows.
    /// </summary>
    private Dictionary<string, string> EnvironmentFor(ProfileValues preset, Dictionary<string, string>? given)
    {
        Dictionary<string, string> environment = new(StringComparer.OrdinalIgnoreCase);
        LayEnvironment(environment, _defaults.Env);
        LayEnvironment(environment, preset.Env);
        if (given is not null)
        {
            LayEnvironment(environment, given);
        }

        return environment;
    }

    /// <summary>
    /// Sets <paramref name="from"/>'s variables on <paramref name="into"/>, replacing one it already holds, and taking a name's
    /// spelling from the layer that set it last.
    /// </summary>
    private static void LayEnvironment(Dictionary<string, string> into, IEnumerable<KeyValuePair<string, string>> from)
    {
        foreach ((string name, string value) in from)
        {
            into.Remove(name);
            into[name] = value;
        }
    }

    /// <summary>
    /// Lays the top level's <c>projectSettings</c>, then the preset's, then the call's over one another, per setting, and renders
    /// them as the block the run writes (<see cref="ProjectSettingsText.Block"/>), which refuses a name or a value override.cfg
    /// cannot take.
    /// </summary>
    private string ProjectSettingsFor(ProfileValues preset, Dictionary<string, JsonElement>? given)
    {
        Dictionary<string, JsonElement> settings = new(StringComparer.Ordinal);
        LaySettings(settings, _defaults.ProjectSettings);
        LaySettings(settings, preset.ProjectSettings);
        if (given is not null)
        {
            LaySettings(settings, given);
        }

        return ProjectSettingsText.Block(settings, "options.projectSettings", problem => new McpException(problem));
    }

    /// <summary>Sets <paramref name="from"/>'s settings on <paramref name="into"/>, each replacing the one of the same name.</summary>
    private static void LaySettings(Dictionary<string, JsonElement> into, IEnumerable<KeyValuePair<string, JsonElement>> from)
    {
        foreach ((string name, JsonElement value) in from)
        {
            into[name] = value;
        }
    }

    private List<string> EngineArgsFor(ProfileValues preset, IReadOnlyList<string> engineArgs)
    {
        string? resolution = preset.Resolution ?? _defaults.Resolution;
        List<string> arguments = resolution is null ? [] : ["--resolution", resolution];
        arguments.AddRange(_defaults.EngineArgs);
        arguments.AddRange(preset.EngineArgs);
        arguments.AddRange(engineArgs);
        return arguments;
    }

    private bool QuietFor(ProfileValues preset, bool? quiet) => quiet ?? preset.Quiet ?? _defaults.Quiet ?? true;

    private string? SceneFor(ProfileValues preset, string? scene) => scene ?? preset.Scene ?? _defaults.Scene;

    /// <summary>
    /// The run's audibility: options', else the preset's, else the top level's, false when all three leave it out; refused when it
    /// is true off a quiet run, with mute true or with record.
    /// </summary>
    /// <exception cref="McpException">audible is true and the run is not quiet, is muted, or records.</exception>
    private bool AudibleFor(ProfileValues preset, RunOptions options, bool quiet)
    {
        bool audible = options.Audible ?? preset.Audible ?? _defaults.Audible ?? false;
        options.CheckAudible(quiet);
        return audible;
    }

    private ProfileValues PresetFor(string? name)
    {
        if (name is null)
        {
            return ProfileValues.None;
        }

        if (!Exists)
        {
            throw new McpException(
                $"options.preset \"{name}\" names a preset, but the project has no {FileName}: looked for {FilePath}. Create it "
                    + "beside project.godot with a \"presets\" object, or leave options.preset out."
            );
        }

        return _presets.TryGetValue(name, out ProfileValues? preset) ? preset : throw UnknownPreset(name);
    }

    private McpException UnknownPreset(string name)
    {
        if (_presets.Count == 0)
        {
            return new McpException(
                $"options.preset \"{name}\" is not in {FilePath}, which has no presets. Add it under \"presets\", or leave " + "options.preset out."
            );
        }

        string names = string.Join(
            ", ",
            _presets
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => entry.Value.Description is { } description ? $"{entry.Key} ({description})" : entry.Key)
        );
        return new McpException($"options.preset \"{name}\" is not in {FilePath}; its presets are {names}. Pass one of those.");
    }

    private static JsonDocument Parse(string text, string path)
    {
        JsonDocumentOptions options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        try
        {
            return JsonDocument.Parse(text, options);
        }
        catch (JsonException e)
        {
            long line = (e.LineNumber ?? 0) + 1;
            long column = (e.BytePositionInLine ?? 0) + 1;
            int trailer = e.Message.IndexOf(" LineNumber:", StringComparison.Ordinal);
            string reason = trailer < 0 ? e.Message : e.Message[..trailer];
            throw new McpException($"{path} is not valid JSON (line {line}, column {column}): {reason} Fix the JSON there.", e);
        }
    }

    private static Dictionary<string, ProfileValues> ReadPresets(Dictionary<string, JsonElement> keys, Place top)
    {
        Dictionary<string, ProfileValues> presets = new(StringComparer.Ordinal);
        if (!keys.TryGetValue("presets", out JsonElement all))
        {
            return presets;
        }

        foreach (JsonProperty entry in Expect(all, JsonValueKind.Object, "presets", top).EnumerateObject())
        {
            Place place = new(top.Path, $"preset \"{entry.Name}\"");
            Dictionary<string, JsonElement> presetKeys = Keys(entry.Value, PresetKeys, place);
            ProfileValues preset = ReadValues(presetKeys, place, ReadSession(presetKeys, place), ReadDescription(presetKeys, place));
            if (!presets.TryAdd(entry.Name, preset))
            {
                throw Refused(top, $"the preset \"{entry.Name}\" appears twice in \"presets\"; keep one");
            }
        }

        return presets;
    }

    private static ProfileValues ReadValues(Dictionary<string, JsonElement> keys, Place place, string? session, string? description)
    {
        IReadOnlyDictionary<string, string> env = ReadEnvironment(keys, place, place.Where);
        CheckEnvironment(env, "\"env\"", problem => Refused(place, problem));
        IReadOnlyDictionary<string, JsonElement> settings = ReadProjectSettings(keys, place);
        CheckProjectSettings(settings, place);
        return new(
            ReadString(keys, "scene", place),
            ReadStrings(keys, "userArgs", place),
            ReadStrings(keys, "engineArgs", place),
            ReadResolution(keys, place),
            ReadBool(keys, "quiet", place),
            ReadBool(keys, "audible", place),
            session,
            description,
            env,
            settings
        )
        {
            UserData = keys.TryGetValue(UserDataKey, out JsonElement userData)
                ? UserDataChoice.Parse(userData, problem => Refused(place, problem))
                : null,
        };
    }

    /// <summary>
    /// Refuses a variable a run's <c>env</c> cannot set: a name that is empty or holds '=', or that names a bridge variable, a name
    /// another one here holds in another case, and a value that is missing or holds a NUL.
    /// </summary>
    /// <param name="variables">The variables to check, the call's or the file's.</param>
    /// <param name="source">Where they came from, which the refusal names.</param>
    /// <param name="refuse">How that place's refusal is raised, so each place's reads as it does.</param>
    private static void CheckEnvironment(IEnumerable<KeyValuePair<string, string>> variables, string source, Func<string, McpException> refuse)
    {
        Dictionary<string, string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string value) in variables)
        {
            CheckEnvironmentName(name, source, refuse);
            CheckEnvironmentSpelling(seen, name, source, refuse);
            CheckEnvironmentValue(value, name, source, refuse);
        }
    }

    /// <summary>Refuses a name that is empty or holds '=', and one that names a bridge variable however it is cased.</summary>
    private static void CheckEnvironmentName(string name, string source, Func<string, McpException> refuse)
    {
        if (name.Length == 0 || name.Contains('=', StringComparison.Ordinal) || name.Contains('\0'))
        {
            throw refuse($"{source} has the name \"{name}\", which is empty or holds '='; name a variable");
        }

        if (name.StartsWith(GodotCommandLine.BridgeVariablePrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw refuse(
                $"{source} cannot set \"{name}\": GODOT_MCP_* variables belong to the bridge, which the server sets from the run's " + "own options"
            );
        }
    }

    /// <summary>Refuses a name one the same <c>env</c> already holds in another case, naming both spellings.</summary>
    private static void CheckEnvironmentSpelling(Dictionary<string, string> seen, string name, string source, Func<string, McpException> refuse)
    {
        if (!seen.TryAdd(name, name))
        {
            throw refuse($"{source} names \"{seen[name]}\" and \"{name}\", which are one variable; keep one");
        }
    }

    /// <summary>Refuses a value that is missing, or that holds a NUL, which would cut the environment block at it.</summary>
    private static void CheckEnvironmentValue(string? value, string name, string source, Func<string, McpException> refuse)
    {
        if (value is null)
        {
            throw refuse($"{source} gives \"{name}\" no value; give it a string");
        }

        if (value.Contains('\0', StringComparison.Ordinal))
        {
            throw refuse($"{source} gives \"{name}\" a value holding a NUL character; remove it");
        }
    }

    /// <summary>The object's keys, each checked against <paramref name="allowed"/> and seen once.</summary>
    private static Dictionary<string, JsonElement> Keys(JsonElement element, string[] allowed, Place place)
    {
        Dictionary<string, JsonElement> keys = new(StringComparer.Ordinal);
        foreach (JsonProperty property in ExpectObject(element, place).EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw UnknownKey(property.Name, allowed, place);
            }

            AddOnce(keys, property, place);
        }

        return keys;
    }

    private static void AddOnce(Dictionary<string, JsonElement> keys, JsonProperty property, Place place)
    {
        if (!keys.TryAdd(property.Name, property.Value))
        {
            throw Refused(place, $"the key \"{property.Name}\" appears twice; keep one");
        }
    }

    private static McpException UnknownKey(string key, string[] allowed, Place place)
    {
        string hint = key == "session" && !allowed.Contains("session", StringComparer.Ordinal) ? "; session belongs inside a preset" : "";
        return Refused(place, $"unknown key \"{key}\"; the allowed keys are {string.Join(", ", allowed)}{hint}. Remove or rename it");
    }

    private static JsonElement ExpectObject(JsonElement element, Place place) =>
        element.ValueKind == JsonValueKind.Object
            ? element
            : throw Refused(place, $"expected a JSON object ({{ ... }}), not {Describe(element.ValueKind)}");

    private static string? ReadString(Dictionary<string, JsonElement> keys, string key, Place place) =>
        keys.TryGetValue(key, out JsonElement value) ? Expect(value, JsonValueKind.String, key, place).GetString() : null;

    private static bool? ReadBool(Dictionary<string, JsonElement> keys, string key, Place place)
    {
        if (!keys.TryGetValue(key, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : throw Refused(place, $"\"{key}\" must be true or false, not {Describe(value.ValueKind)}");
    }

    private static List<string> ReadStrings(Dictionary<string, JsonElement> keys, string key, Place place)
    {
        if (!keys.TryGetValue(key, out JsonElement value))
        {
            return [];
        }

        List<string> strings = [];
        foreach (JsonElement item in Expect(value, JsonValueKind.Array, key, place).EnumerateArray())
        {
            strings.Add(
                item.ValueKind == JsonValueKind.String
                    ? item.GetString()!
                    : throw Refused(place, $"\"{key}\" must be an array of strings; it holds {Describe(item.ValueKind)}")
            );
        }

        return strings;
    }

    /// <summary>The top-level <c>prepWrapper</c>, a non-empty array of non-empty strings; null when the key is absent.</summary>
    private static List<string>? ReadPrepWrapper(Dictionary<string, JsonElement> keys, Place place)
    {
        if (!keys.TryGetValue(PrepWrapperKey, out JsonElement value))
        {
            return null;
        }

        const string Shape =
            $"\"{PrepWrapperKey}\" must be a non-empty array of non-empty strings, the program and then its arguments, "
            + "e.g. [\"gate\", \"run\", \"--log\", \"{log}\", \"--\"]";
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw Refused(place, $"{Shape}; it is {Describe(value.ValueKind)}");
        }

        List<string> command = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            string element =
                item.ValueKind == JsonValueKind.String ? item.GetString()! : throw Refused(place, $"{Shape}; it holds {Describe(item.ValueKind)}");
            command.Add(element.Length > 0 ? element : throw Refused(place, $"{Shape}; its item {command.Count + 1} is an empty string"));
        }

        return command.Count > 0 ? command : throw Refused(place, $"{Shape}; it is empty");
    }

    /// <summary>The <c>scratch</c> section, checked key by key; null when the key is absent.</summary>
    private static ScratchProfile? ReadScratch(Dictionary<string, JsonElement> keys, Place top)
    {
        if (!keys.TryGetValue(ScratchKey, out JsonElement value))
        {
            return null;
        }

        Place place = new(top.Path, ScratchKey);
        Dictionary<string, JsonElement> scratch = Keys(value, ScratchKeys, place);
        return new ScratchProfile(
            ReadString(scratch, "folder", place),
            scratch.ContainsKey("userArgs") ? ReadStrings(scratch, "userArgs", place) : null,
            scratch.ContainsKey("engineArgs") ? ReadStrings(scratch, "engineArgs", place) : null,
            ReadMap(scratch, "pace", place, (scene, pace) => ReadPace(scene, pace, place)),
            ReadMap(scratch, "ceilings", place, (scene, ceiling) => ReadCeiling(scene, ceiling, place)),
            ReadMap(scratch, "known", place, (scene, reason) => ReadReason(scene, reason, place)),
            scratch.TryGetValue("patterns", out JsonElement patterns)
                ? ReadPatterns(patterns, PatternList.Patterns, place)
                : ScratchProfile.DefaultPatterns
        )
        {
            Parallel = ReadParallel(scratch, place),
            WarningsRed = ReadWarnings(scratch, place),
            MemoryCeilings = ReadMap(scratch, "memoryCeilings", place, (scene, ceiling) => ReadMemoryCeiling(scene, ceiling, place)),
            UserData = scratch.TryGetValue(UserDataKey, out JsonElement userData)
                ? UserDataChoice.Parse(userData, problem => Refused(place, problem))
                : null,
            Setup = ReadMap<ScratchSetup>(scratch, "setup", place, (scene, steps) => ReadSetup(scene, steps, place)),
            Expect = scratch.TryGetValue(ExpectKey, out JsonElement expect) ? ReadPatterns(expect, PatternList.Expect, place) : [],
            ExpectFor = ReadMap<IReadOnlyList<ScratchPattern>>(
                scratch,
                ExpectForKey,
                place,
                (scene, list) => ReadPatterns(list, PatternList.ExpectFor(scene), place)
            ),
        };
    }

    /// <summary>Whether the section's <c>warnings</c> is "red", which judges a warning as an error; false when the key is absent.</summary>
    private static bool ReadWarnings(Dictionary<string, JsonElement> keys, Place place)
    {
        if (!keys.TryGetValue(WarningsKey, out JsonElement value))
        {
            return false;
        }

        if (value.ValueKind == JsonValueKind.String && value.GetString() == WarningsRed)
        {
            return true;
        }

        string said = value.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? Describe(value.ValueKind) : value.GetRawText();
        throw Refused(place, $"scratch.{WarningsKey} is {said}; it takes \"{WarningsRed}\", which judges a warning as an error, or is left out");
    }

    /// <summary>The section's <c>parallel</c>, a whole number of scenes at once from 1 to 4; 1 when the key is absent.</summary>
    private static int ReadParallel(Dictionary<string, JsonElement> keys, Place place)
    {
        if (!keys.TryGetValue("parallel", out JsonElement value))
        {
            return ScratchProfile.DefaultParallel;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parallel) && ScratchProfile.IsParallel(parallel)
            ? parallel
            : throw Refused(
                place,
                $"\"parallel\" must be a whole number from 1 to {ScratchProfile.MaxParallel}, not "
                    + (value.ValueKind == JsonValueKind.Number ? value.GetRawText() : Describe(value.ValueKind))
            );
    }

    /// <summary>
    /// The <c>processes</c> section: each process's command, folder, environment, ready line, description and prep command,
    /// keyed by its name in file order; empty when the key is absent.
    /// </summary>
    private static Dictionary<string, ProcessProfile> ReadProcesses(Dictionary<string, JsonElement> keys, Place top, string projectDir)
    {
        Dictionary<string, ProcessProfile> processes = new(StringComparer.Ordinal);
        if (!keys.TryGetValue(ProcessesKey, out JsonElement value))
        {
            return processes;
        }

        foreach (JsonProperty entry in Expect(value, JsonValueKind.Object, ProcessesKey, top).EnumerateObject())
        {
            Place place = new(top.Path, $"{ProcessesKey}.{entry.Name}");
            Dictionary<string, JsonElement> process = Keys(entry.Value, ProcessKeys, place);
            ProcessProfile read = new(
                ReadCommand(process, place, "command"),
                ReadCwd(process, place, projectDir),
                ReadEnvironment(process, place, $"\"{entry.Name}\""),
                ReadReady(process, place),
                ReadProcessDescription(process, place),
                ReadPrep(process, place)
            );
            if (!processes.TryAdd(entry.Name, read))
            {
                throw Refused(top, $"the process \"{entry.Name}\" appears twice in \"{ProcessesKey}\"; keep one");
            }
        }

        return processes;
    }

    /// <summary>A process's <c>command</c> or <c>prep</c>: a non-empty array of non-empty strings, the program and then its arguments.</summary>
    private static string[] ReadCommand(Dictionary<string, JsonElement> keys, Place place, string key)
    {
        if (!keys.TryGetValue(key, out JsonElement value))
        {
            throw Refused(place, $"\"{key}\" is missing; a process needs the program and then its arguments. Add it");
        }

        string shape = $"\"{key}\" must be a non-empty array of non-empty strings, the program and then its arguments";
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw Refused(place, $"{shape}; it is {Describe(value.ValueKind)}");
        }

        List<string> command = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            string element =
                item.ValueKind == JsonValueKind.String ? item.GetString()! : throw Refused(place, $"{shape}; it holds {Describe(item.ValueKind)}");
            command.Add(element.Length > 0 ? element : throw Refused(place, $"{shape}; its item {command.Count + 1} is an empty string"));
        }

        return command.Count > 0 ? [.. command] : throw Refused(place, $"{shape}; it is empty");
    }

    /// <summary>
    /// A process's <c>prep</c>: the command run once before the process starts, in the shape <c>command</c> takes; null when
    /// the key is absent, so a process that declares none behaves as it did before the key existed.
    /// </summary>
    private static string[]? ReadPrep(Dictionary<string, JsonElement> keys, Place place) =>
        keys.ContainsKey(PrepKey) ? ReadCommand(keys, new Place(place.Path, $"{place.Where}.{PrepKey}"), PrepKey) : null;

    /// <summary>
    /// A process's <c>cwd</c>: the folder it runs in, resolved against the project folder; null when the key is absent, which
    /// runs it in the project folder.
    /// </summary>
    private static string? ReadCwd(Dictionary<string, JsonElement> keys, Place place, string projectDir)
    {
        if (!keys.TryGetValue("cwd", out JsonElement value))
        {
            return null;
        }

        string text =
            value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } given
                ? given
                : throw Refused(place, "\"cwd\" must be a non-empty string, the folder the process runs in, relative to the project folder");
        string resolved = Path.GetFullPath(Path.Combine(projectDir, text));
        string folder = ProjectPaths.Normalise(projectDir);
        return Path.IsPathRooted(text) || !IsInsideFolder(folder, resolved)
            ? throw Refused(place, $"cwd \"{text}\" leaves the project folder; it must be the folder or a folder inside it")
            : resolved;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or a folder inside it.</summary>
    internal static bool IsInsideFolder(string folder, string path)
    {
        string relative = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !relative.StartsWith("../", StringComparison.Ordinal);
    }

    /// <summary>
    /// The <c>env</c> a section sets: variables laid over the server's own environment; empty when the key is absent. Names that
    /// differ only in case are one variable, as a process's environment holds them on Windows.
    /// <paramref name="label"/> names the section in the refusal a non-string value gets.
    /// </summary>
    private static Dictionary<string, string> ReadEnvironment(Dictionary<string, JsonElement> keys, Place place, string label)
    {
        Dictionary<string, string> environment = new(StringComparer.OrdinalIgnoreCase);
        if (!keys.TryGetValue("env", out JsonElement value))
        {
            return environment;
        }

        foreach (JsonProperty entry in Expect(value, JsonValueKind.Object, "env", place).EnumerateObject())
        {
            string read =
                entry.Value.ValueKind == JsonValueKind.String
                    ? entry.Value.GetString()!
                    : throw Refused(place, $"\"env\" of {label} must hold strings; \"{entry.Name}\" is {Describe(entry.Value.ValueKind)}");
            if (!environment.TryAdd(entry.Name, read))
            {
                string first = environment.Keys.First(name => string.Equals(name, entry.Name, StringComparison.OrdinalIgnoreCase));
                throw Refused(place, $"\"env\" names \"{first}\" and \"{entry.Name}\", which are one variable; keep one");
            }
        }

        return environment;
    }

    /// <summary>
    /// The section's <c>projectSettings</c>: setting names to values, each element its own so it outlives the parsed file; empty
    /// when the key is absent.
    /// </summary>
    private static Dictionary<string, JsonElement> ReadProjectSettings(Dictionary<string, JsonElement> keys, Place place)
    {
        Dictionary<string, JsonElement> settings = new(StringComparer.Ordinal);
        if (!keys.TryGetValue("projectSettings", out JsonElement value))
        {
            return settings;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Refused(place, "\"projectSettings\" must be an object of \"section/key\" names to values");
        }

        foreach (JsonProperty entry in value.EnumerateObject())
        {
            if (!settings.TryAdd(entry.Name, entry.Value.Clone()))
            {
                throw Refused(place, $"\"projectSettings\" names \"{entry.Name}\" twice; keep one");
            }
        }

        return settings;
    }

    /// <summary>
    /// Refuses a setting the file cannot give a run: a name that is not a <c>section/key</c> one or names a setting the bridge's
    /// override.cfg sets, or a value that file cannot hold.
    /// </summary>
    private static void CheckProjectSettings(IReadOnlyDictionary<string, JsonElement> settings, Place place) =>
        ProjectSettingsText.Block(settings, "\"projectSettings\"", problem => Refused(place, Trimmed(problem)));

    /// <summary>The problem without its closing period, which <see cref="Refused"/> adds once.</summary>
    private static string Trimmed(string problem) => problem.EndsWith('.') ? problem[..^1] : problem;

    /// <summary>
    /// A process's <c>ready</c>: the line it must print before run_process returns, as a compiled pattern, and the timeout it
    /// has, 1 to 600000 ms, 60000 when the key sets none; null when the key is absent.
    /// </summary>
    private static ReadyProfile? ReadReady(Dictionary<string, JsonElement> keys, Place place)
    {
        if (!keys.TryGetValue("ready", out JsonElement value))
        {
            return null;
        }

        Place ready = new(place.Path, $"{place.Where}.ready");
        Dictionary<string, JsonElement> readyKeys = Keys(value, ReadyKeys, ready);
        if (!readyKeys.TryGetValue("output", out JsonElement output))
        {
            throw Refused(ready, "\"output\" is missing; \"ready\" needs the regular expression a printed line is matched against");
        }

        string text =
            output.ValueKind == JsonValueKind.String && output.GetString() is { Length: > 0 } pattern
                ? pattern
                : throw Refused(ready, "\"output\" must be a non-empty string, the regular expression a printed line is matched against");
        return new ReadyProfile(text, ReadyTimeout(readyKeys, ready)) { Regex = CompileReady(place, text) };
    }

    /// <summary>A ready pattern compiled as written, with <see cref="ScratchProfile.Compile"/>'s options and timeout.</summary>
    private static Regex CompileReady(Place place, string text)
    {
        try
        {
            return ScratchProfile.Compile(text);
        }
        catch (ArgumentException e)
        {
            Place output = new(place.Path, $"{place.Where}.ready.output");
            string message = $"the pattern \"{text}\" in \"ready.output\" is not a valid .NET regular expression: {e.Message} Fix or remove it";
            throw Refused(output, message);
        }
    }

    /// <summary>A ready timeout: a whole number of milliseconds from 1 to 600000; 60000 when the key is absent.</summary>
    private static int ReadyTimeout(Dictionary<string, JsonElement> keys, Place place)
    {
        if (!keys.TryGetValue("timeoutMs", out JsonElement value))
        {
            return ReadyProfile.DefaultTimeoutMs;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int timeoutMs) && ReadyProfile.IsTimeout(timeoutMs)
            ? timeoutMs
            : throw Refused(place, $"\"timeoutMs\" must be a whole number from 1 to {ReadyProfile.MaxTimeoutMs}; got {Shown(value)}");
    }

    /// <summary>A process's description, a non-empty string saying what it is; null when the key is absent.</summary>
    private static string? ReadProcessDescription(Dictionary<string, JsonElement> keys, Place place)
    {
        string? description = ReadString(keys, "description", place);
        return description is null or { Length: > 0 }
            ? description
            : throw Refused(place, "\"description\" must be a non-empty string, what the process is");
    }

    /// <summary>An object of scene names to values, each read by <paramref name="read"/>; empty when the key is absent.</summary>
    private static Dictionary<string, T> ReadMap<T>(Dictionary<string, JsonElement> keys, string key, Place place, Func<string, JsonElement, T> read)
    {
        Dictionary<string, T> map = new(StringComparer.Ordinal);
        if (!keys.TryGetValue(key, out JsonElement value))
        {
            return map;
        }

        foreach (JsonProperty entry in Expect(value, JsonValueKind.Object, key, place).EnumerateObject())
        {
            if (!map.TryAdd(entry.Name, read(entry.Name, entry.Value)))
            {
                throw Refused(place, $"the scene \"{entry.Name}\" appears twice in \"{key}\"; keep one");
            }
        }

        return map;
    }

    /// <summary>
    /// One scene's pace: a bare number of seconds, or an object of the seconds, the reason for them and, optionally, the paces of
    /// some of its steps, a "timeScale" of 1 and an "exitHold".
    /// </summary>
    private static ScratchPace ReadPace(string scene, JsonElement value, Place place) =>
        ReadNumberOrObject(value, place, $"\"pace\" of \"{scene}\"", pace => ReadObjectPace(scene, pace, place));

    /// <summary>
    /// A pace written as a bare number of seconds, or as an object <paramref name="readObject"/> reads; anything else is refused
    /// naming <paramref name="label"/>.
    /// </summary>
    private static ScratchPace ReadNumberOrObject(JsonElement value, Place place, string label, Func<JsonElement, ScratchPace> readObject)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return new ScratchPace(Seconds(value, place, label), null);
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Refused(
                place,
                $"{label} must be a number of seconds above 0 and at most {ScratchProfile.MaxPaceSeconds}, "
                    + $"or an object {{\"seconds\", \"reason\"}}, not {Describe(value.ValueKind)}"
            );
        }

        return readObject(value);
    }

    /// <summary>
    /// A scene's object pace: "seconds" and "reason", in either order, the reason why the scene needs it, the optional
    /// "steps", the paces of single steps, the optional "timeScale", which can only be 1 and keeps the scene at normal speed, and
    /// the optional "exitHold", the seconds waited after the last played step in place of that step's pace, and the optional
    /// "guard", the hang guard of each of its until steps that sets none of its own.
    /// </summary>
    private static ScratchPace ReadObjectPace(string scene, JsonElement value, Place place)
    {
        Place pace = new(place.Path, $"scratch, pace of \"{scene}\"");
        Dictionary<string, JsonElement> keys = Keys(value, PaceKeys, pace);
        bool normalSpeed = keys.TryGetValue(TimeScaleKey, out JsonElement scale);
        if (normalSpeed)
        {
            CheckNormalSpeed(scale, pace);
        }

        double? exitHold = keys.TryGetValue(ExitHoldKey, out JsonElement hold) ? Seconds(hold, pace, $"\"{ExitHoldKey}\"") : null;
        ScratchPace read = ReadSecondsAndReason(keys, pace) with { NormalSpeed = normalSpeed, ExitHold = exitHold, Guard = ReadGuard(keys, pace) };
        return keys.TryGetValue(StepsKey, out JsonElement steps) ? read with { Steps = ReadStepPaces(steps, pace) } : read;
    }

    /// <summary>Refuses a pace's "timeScale" other than 1, the only value it takes.</summary>
    private static void CheckNormalSpeed(JsonElement value, Place pace)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double scale) || scale != 1)
        {
            throw Refused(
                pace,
                $"\"{TimeScaleKey}\" is {Shown(value)}; a pace entry's \"timeScale\" can only be 1, which keeps the scene at normal speed. "
                    + "Remove it, or set it to 1"
            );
        }
    }

    /// <summary>
    /// A scene's "steps": step keys, each a step's index or its name, to paces, each a bare number or an object of the seconds, the
    /// reason and, optionally, "optional", which lets the key match no step without a warning; which step a key names is only known
    /// once the scene has started.
    /// </summary>
    private static Dictionary<string, ScratchPace> ReadStepPaces(JsonElement value, Place pace)
    {
        Dictionary<string, ScratchPace> steps = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in Expect(value, JsonValueKind.Object, StepsKey, pace).EnumerateObject())
        {
            Place step = new(pace.Path, $"{pace.Where}, step \"{entry.Name}\"");
            ScratchPace read = ReadNumberOrObject(
                entry.Value,
                pace,
                $"\"{StepsKey}\" entry \"{entry.Name}\"",
                stepPace => ReadStepPace(stepPace, step)
            );
            if (!steps.TryAdd(entry.Name, read))
            {
                throw Refused(pace, $"the step key \"{entry.Name}\" appears twice in \"{StepsKey}\"; keep one");
            }
        }

        return steps;
    }

    /// <summary>
    /// A step's object pace: "seconds" and "reason", the optional "optional", which lets its key match no step, and the optional
    /// "guard", the step's hang guard when it has an until.
    /// </summary>
    private static ScratchPace ReadStepPace(JsonElement value, Place step)
    {
        Dictionary<string, JsonElement> keys = Keys(value, StepPaceObjectKeys, step);
        return ReadSecondsAndReason(keys, step) with { Optional = ReadBool(keys, OptionalKey, step) ?? false, Guard = ReadGuard(keys, step) };
    }

    /// <summary>An object pace's optional "guard": seconds above the default hang guard and at most the longest; null when unset.</summary>
    private static double? ReadGuard(Dictionary<string, JsonElement> keys, Place place) =>
        keys.TryGetValue(GuardKey, out JsonElement value) ? Guard(value, place) : null;

    private static double Guard(JsonElement value, Place place) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double seconds) && seconds > MinGuardSeconds && seconds <= MaxGuardSeconds
            ? seconds
            : throw Refused(
                place,
                $"\"{GuardKey}\" must be a number of seconds above {MinGuardSeconds} and at most {MaxGuardSeconds}, not {Shown(value)}; "
                    + $"it bounds an until step whose condition never holds, and the default is {MinGuardSeconds}"
            );

    /// <summary>An object pace's "seconds" and "reason", both required.</summary>
    private static ScratchPace ReadSecondsAndReason(Dictionary<string, JsonElement> keys, Place pace)
    {
        if (!keys.TryGetValue("seconds", out JsonElement seconds))
        {
            throw Refused(pace, MissingPaceKey("seconds"));
        }

        if (!keys.TryGetValue("reason", out JsonElement reason))
        {
            throw Refused(pace, MissingPaceKey("reason"));
        }

        return new ScratchPace(Seconds(seconds, pace, "\"seconds\""), ReadPaceReason(reason, pace));
    }

    private static string MissingPaceKey(string key) =>
        $"\"{key}\" is missing; an object pace needs both \"seconds\" and \"reason\". Add it, or write the pace as a bare number of "
        + "seconds, which cannot carry a timeScale, exitHold or guard";

    private static string ReadPaceReason(JsonElement value, Place place) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } reason
            ? reason
            : throw Refused(place, "\"reason\" must be a non-empty string, why the scene needs this pace");

    /// <summary>A JSON number as a pace in seconds; out of range or not a number is refused naming <paramref name="key"/>.</summary>
    private static double Seconds(JsonElement value, Place place, string key) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double seconds) && ScratchProfile.IsPace(seconds)
            ? seconds
            : throw Refused(place, $"{key} must be a number of seconds above 0 and at most {ScratchProfile.MaxPaceSeconds}, not {Shown(value)}");

    private static string Shown(JsonElement value) => value.ValueKind == JsonValueKind.Number ? value.GetRawText() : Describe(value.ValueKind);

    private static string ReadReason(string scene, JsonElement value, Place place) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } reason
            ? reason
            : throw Refused(place, $"\"known\" of \"{scene}\" must be a non-empty string, the reason the scene is known to fail");

    /// <summary>
    /// One scene's ceiling: a number of seconds for both modes, or an object of the optional "headless" and "windowed", each a
    /// number of seconds; a mode the object does not name derives its ceiling from the paces.
    /// </summary>
    /// <exception cref="McpException">It is neither, a mode is not a number in range, or it names an unknown key.</exception>
    private static ProfileCeilings ReadCeiling(string scene, JsonElement value, Place place)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return new ProfileCeilings(CeilingSeconds(scene, value, place), null, null);
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Refused(
                place,
                $"scratch.ceilings.{scene} must be a number of seconds above 0 and at most {ScratchProfile.MaxCeilingSeconds}, or an "
                    + $"object of \"{HeadlessKey}\" and \"{WindowedKey}\"; got {Shown(value)}"
            );
        }

        Place modes = new(place.Path, $"{place.Where}, ceilings of \"{scene}\"");
        Dictionary<string, JsonElement> keys = Keys(value, CeilingModeKeys, modes);
        return new ProfileCeilings(
            null,
            keys.TryGetValue(HeadlessKey, out JsonElement headless) ? CeilingSeconds($"{scene}.{HeadlessKey}", headless, modes) : null,
            keys.TryGetValue(WindowedKey, out JsonElement windowed) ? CeilingSeconds($"{scene}.{WindowedKey}", windowed, modes) : null
        );
    }

    /// <summary>A ceiling's seconds: a number above 0 and at most <see cref="ScratchProfile.MaxCeilingSeconds"/>.</summary>
    /// <exception cref="McpException">It is no such number.</exception>
    private static double CeilingSeconds(string key, JsonElement value, Place place) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double seconds) && ScratchProfile.IsCeiling(seconds)
            ? seconds
            : throw Refused(
                place,
                $"scratch.ceilings.{key} must be a number of seconds above 0 and at most {ScratchProfile.MaxCeilingSeconds}; got {Shown(value)}"
            );

    /// <summary>
    /// One scene's memory ceiling: a number of megabytes from <see cref="ScratchProfile.MinMemoryCeilingMegabytes"/> to
    /// <see cref="ScratchProfile.MaxMemoryCeilingMegabytes"/>.
    /// </summary>
    private static double ReadMemoryCeiling(string scene, JsonElement value, Place place) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double megabytes) && ScratchProfile.IsMemoryCeiling(megabytes)
            ? megabytes
            : throw Refused(
                place,
                $"scratch.memoryCeilings.{scene} must be a number of megabytes at least {ScratchProfile.MinMemoryCeilingMegabytes} "
                    + $"and at most {ScratchProfile.MaxMemoryCeilingMegabytes}; got {Shown(value)}"
            );

    /// <summary>
    /// One scene's declared setup steps: a non-empty array of step keys, each an index written plainly or a step's exact name,
    /// which step each names only known once the scene has started; or an object of the scene-wide "always" list and the "steps"
    /// map, each step key to the setup steps of its own, a partial run adding a step's list only when it selects that step.
    /// </summary>
    private static ScratchSetup ReadSetup(string scene, JsonElement value, Place place)
    {
        string label = $"scratch.setup.{scene}";
        Place objectPlace = new(place.Path, $"scratch, setup of \"{scene}\"");
        return value.ValueKind switch
        {
            JsonValueKind.Array => new ScratchSetup(ReadSetupKeys(value, label, place)),
            JsonValueKind.Object => ReadSetupParts(Keys(value, SetupObjectKeys, objectPlace), label, place),
            _ => throw Refused(
                place,
                $"{label} must be an array of setup steps or an object {{always?, steps?}}, not {Describe(value.ValueKind)}; {SetupStepShape}"
            ),
        };
    }

    /// <summary>One scene's setup written as an object: the scene-wide "always" list and the "steps" map, at least one of them.</summary>
    private static ScratchSetup ReadSetupParts(Dictionary<string, JsonElement> keys, string label, Place place)
    {
        if (!keys.ContainsKey(AlwaysKey) && !keys.ContainsKey(StepsKey))
        {
            throw Refused(place, $"{label} must name always or steps; it names neither");
        }

        IReadOnlyList<string> always = keys.TryGetValue(AlwaysKey, out JsonElement list) ? ReadSetupKeys(list, $"{label}.{AlwaysKey}", place) : [];
        IReadOnlyDictionary<string, IReadOnlyList<string>> steps = keys.TryGetValue(StepsKey, out JsonElement map)
            ? ReadSetupMap(map, label, place)
            : ReadOnlyDictionary<string, IReadOnlyList<string>>.Empty;
        return new ScratchSetup(always, steps);
    }

    /// <summary>A scene's "steps": step keys, each a step's index or its name, to the setup steps that step needs.</summary>
    private static Dictionary<string, IReadOnlyList<string>> ReadSetupMap(JsonElement value, string label, Place place)
    {
        string stepsLabel = $"{label}.{StepsKey}";
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Refused(place, $"{stepsLabel} must be an object of step keys to setup steps, not {Describe(value.ValueKind)}");
        }

        Dictionary<string, IReadOnlyList<string>> steps = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in value.EnumerateObject())
        {
            if (!steps.TryAdd(entry.Name, ReadSetupKeys(entry.Value, $"{stepsLabel}.{entry.Name}", place)))
            {
                throw Refused(place, $"{stepsLabel} names the step key \"{entry.Name}\" twice; keep one");
            }
        }

        return steps.Count > 0 ? steps : throw Refused(place, $"{stepsLabel} must name at least one step; it is empty");
    }

    /// <summary>One setup list: a non-empty array of step keys, each an index written plainly or a step's exact name.</summary>
    private static List<string> ReadSetupKeys(JsonElement value, string label, Place place)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw Refused(place, $"{label} must be an array of setup steps, not {Describe(value.ValueKind)}; {SetupStepShape}");
        }

        List<string> steps = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            steps.Add(SetupKey(item, label, steps.Count + 1, place));
        }

        return steps.Count > 0 ? steps : throw Refused(place, $"{label} must name at least one step; it is empty");
    }

    /// <summary>One setup entry as it is kept: an index written plainly, or a step's exact name.</summary>
    private static string SetupKey(JsonElement value, string label, int item, Place place) =>
        value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out double index) && index >= 0 && index <= int.MaxValue && index == Math.Floor(index) => (
                (int)index
            ).ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String when value.GetString() is { Length: > 0 } name => name,
            JsonValueKind.String => throw Refused(place, $"{label} item {item} is an empty string; {SetupStepShape}"),
            _ => throw Refused(place, $"{label} item {item} is {Shown(value)}; {SetupStepShape}"),
        };

    /// <summary>
    /// A list of patterns (the section's <c>patterns</c>, <c>expect</c>, or one scene's <c>expectFor</c> entry), each compiled as
    /// written: case-sensitive, anchored only where it anchors itself.
    /// </summary>
    private static List<ScratchPattern> ReadPatterns(JsonElement value, PatternList list, Place place)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw Refused(place, $"{list.Label} must be an array, not {Describe(value.ValueKind)}");
        }

        List<ScratchPattern> patterns = [];
        int item = 0;
        foreach (JsonElement entry in value.EnumerateArray())
        {
            patterns.Add(ReadPattern(entry, ++item, list, place));
        }

        return patterns;
    }

    /// <summary>One item of a pattern list: a bare string, or an object of the pattern and the reason for it.</summary>
    private static ScratchPattern ReadPattern(JsonElement value, int item, PatternList list, Place place)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            return Pattern(place, value.GetString()!, reason: null, list);
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Refused(
                place,
                $"{list.Label} must be an array of regular expressions, each a string or an object {{\"pattern\", \"reason\"}}; "
                    + $"item {item} is {Describe(value.ValueKind)}"
            );
        }

        Place slot = new(place.Path, $"scratch, {list.Item} {item}");
        Dictionary<string, JsonElement> keys = Keys(value, PatternKeys, slot);
        foreach (string required in PatternKeys)
        {
            if (!keys.ContainsKey(required))
            {
                throw Refused(slot, MissingPatternKey(required));
            }
        }

        return Pattern(place, ReadString(keys, "pattern", slot)!, ReadPatternReason(keys, slot, list), list);
    }

    private static string MissingPatternKey(string key) =>
        $"\"{key}\" is missing; an object pattern needs both \"pattern\" and \"reason\". Add it, or write the pattern as a bare string";

    /// <summary>An object pattern's reason, a non-empty string saying what the list's reasons say.</summary>
    private static string ReadPatternReason(Dictionary<string, JsonElement> keys, Place slot, PatternList list)
    {
        JsonElement reason = keys["reason"];
        return reason.ValueKind == JsonValueKind.String && reason.GetString() is { Length: > 0 } text
            ? text
            : throw Refused(slot, $"\"reason\" must be a non-empty string, {list.Reason}");
    }

    /// <summary>A pattern compiled as written, with the reason from an object item; null for a bare string.</summary>
    private static ScratchPattern Pattern(Place place, string text, string? reason, PatternList list)
    {
        try
        {
            return new ScratchPattern(ScratchProfile.Compile(text), reason);
        }
        catch (ArgumentException e)
        {
            string message = $"the pattern \"{text}\" in {list.Label} is not a valid .NET regular expression: {e.Message} Fix or remove it";
            throw Refused(place, message);
        }
    }

    /// <summary>
    /// Which pattern list is read, for its refusals: its name as they quote it, the name an object item's place carries, and
    /// what an object item's reason says.
    /// </summary>
    private sealed record PatternList(string Label, string Item, string Reason)
    {
        private const string ExpectReason = "why the scene must print a line matching it";

        public static readonly PatternList Patterns = new("\"patterns\"", "pattern", "why a line matching it fails a step");

        public static readonly PatternList Expect = new($"\"{ExpectKey}\"", $"{ExpectKey} pattern", ExpectReason);

        public static PatternList ExpectFor(string scene) =>
            new($"\"{ExpectForKey}\" of \"{scene}\"", $"{ExpectForKey} \"{scene}\" pattern", ExpectReason);
    }

    private static string? ReadResolution(Dictionary<string, JsonElement> keys, Place place)
    {
        string? resolution = ReadString(keys, "resolution", place);
        return resolution is null || ResolutionPattern().IsMatch(resolution)
            ? resolution
            : throw Refused(
                place,
                $"\"resolution\" is \"{resolution}\"; it must be WIDTHxHEIGHT in pixels, with a lowercase x and no spaces, " + "e.g. \"1280x720\""
            );
    }

    /// <summary>A preset's description, a non-empty string saying what the preset is for; null when the key is absent.</summary>
    private static string? ReadDescription(Dictionary<string, JsonElement> keys, Place place)
    {
        string? description = ReadString(keys, "description", place);
        return description is null or { Length: > 0 }
            ? description
            : throw Refused(place, "\"description\" must be a non-empty string, what the preset is for");
    }

    /// <summary>A preset's session, checked by the same rule as run_project's options.session.</summary>
    private static string? ReadSession(Dictionary<string, JsonElement> keys, Place place)
    {
        string? session = ReadString(keys, "session", place);
        try
        {
            // Only NameFor's name check applies: the folder it takes is unused when a session is given.
            return session is null ? null : SessionRegistry.NameFor(session, Path.GetDirectoryName(place.Path) ?? place.Path);
        }
        catch (SessionException e)
        {
            throw new McpException($"{place.Path} ({place.Where}): \"session\" is refused: {e.Message} Rename it.", e);
        }
    }

    private static JsonElement Expect(JsonElement value, JsonValueKind kind, string key, Place place) =>
        value.ValueKind == kind ? value : throw Refused(place, $"\"{key}\" must be {Describe(kind)}, not {Describe(value.ValueKind)}");

    private static string Describe(JsonValueKind kind) =>
        kind switch
        {
            JsonValueKind.String => "a string",
            JsonValueKind.Number => "a number",
            JsonValueKind.True or JsonValueKind.False => "true or false",
            JsonValueKind.Array => "an array",
            JsonValueKind.Object => "an object",
            _ => "null",
        };

    private static McpException Refused(Place place, string problem) => new($"{place.Path} ({place.Where}): {problem}.");

    [GeneratedRegex(@"\A[1-9][0-9]*x[1-9][0-9]*\z")]
    internal static partial Regex ResolutionPattern();

    /// <summary>Where in the file a value is: the file's path, and "top level", "preset \"name\"" or "scratch".</summary>
    private sealed record Place(string Path, string Where);
}

/// <summary>
/// A scene's declared setup steps: the scene-wide list every partial run adds, and the per-step lists, each added when the run
/// selects that step. Each key is a step's index written plainly or its exact name, which step it names only known once the
/// scene has started.
/// </summary>
internal sealed record ScratchSetup(IReadOnlyList<string> Always, IReadOnlyDictionary<string, IReadOnlyList<string>> Steps)
{
    /// <summary>No setup steps: no scene-wide list and no step with a list of its own.</summary>
    public static readonly ScratchSetup None = new([], ReadOnlyDictionary<string, IReadOnlyList<string>>.Empty);

    /// <summary>A scene's setup written as one scene-wide list, no step having a list of its own.</summary>
    public ScratchSetup(IReadOnlyList<string> always)
        : this(always, ReadOnlyDictionary<string, IReadOnlyList<string>>.Empty) { }
}

/// <summary>
/// One scene's ceiling in the profile: a number of seconds for both modes, or an object naming "headless" and/or "windowed";
/// a mode it does not name derives the scene's ceiling from the paces.
/// </summary>
internal sealed record ProfileCeilings(double? Both, double? Headless, double? Windowed)
{
    /// <summary>The ceiling a run in one mode uses, in seconds; null derives it from the paces.</summary>
    public double? For(bool windowed) => (windowed ? Windowed : Headless) ?? Both;
}

/// <summary>
/// godot-mcp.json's <c>scratch</c> section: the folder whose scenes run_scratches plays when given none, the user arguments a
/// scratch run starts with in place of the top-level ones (null when the section sets none), the engine arguments each scene's
/// game launches with before --, after the runner's own --headless and --time-scale (null when the section sets none), each
/// scene's pace in seconds and why, each scene's own ceiling of load-adjusted time in seconds for both modes or one, each
/// scene's own memory ceiling in megabytes, each scene's declared setup steps,
/// the scenes known to fail with the reason, the patterns a step's output lines fail it by, the patterns every scene's output
/// and each scene's own must match a line of, and how many scenes play at once.
/// </summary>
internal sealed record ScratchProfile(
    string? Folder,
    IReadOnlyList<string>? UserArgs,
    IReadOnlyList<string>? EngineArgs,
    IReadOnlyDictionary<string, ScratchPace> Pace,
    IReadOnlyDictionary<string, ProfileCeilings> Ceilings,
    IReadOnlyDictionary<string, string> Known,
    IReadOnlyList<ScratchPattern> Patterns
)
{
    /// <summary>The longest pace, in seconds: a step's wait is a gameMs wait_for, at most 120000 ms.</summary>
    public const int MaxPaceSeconds = RuntimeTools.MaxWaitGameMs / 1000;

    /// <summary>The longest ceiling a scene can be given, in seconds.</summary>
    public const int MaxCeilingSeconds = 3600;

    /// <summary>The smallest memory ceiling a scene can be given, in megabytes.</summary>
    public const int MinMemoryCeilingMegabytes = 64;

    /// <summary>The largest memory ceiling a scene can be given, in megabytes.</summary>
    public const int MaxMemoryCeilingMegabytes = 1048576;

    /// <summary>How many scenes play at once when neither options.parallel nor the section sets it.</summary>
    public const int DefaultParallel = 1;

    /// <summary>The most scenes that play at once.</summary>
    public const int MaxParallel = 4;

    /// <summary>How many scenes play at once, from 1 to <see cref="MaxParallel"/>.</summary>
    public int Parallel { get; init; } = DefaultParallel;

    /// <summary>
    /// The section's warnings "red": a warning the game logs (push_warning, an engine warning) fails the boot, a step or the exit
    /// as an error does; false when the section leaves the key out.
    /// </summary>
    public bool WarningsRed { get; init; }

    /// <summary>
    /// The section's userData, the scratch <c>user://</c> each scene's game gets; null when the section sets none.
    /// </summary>
    public UserDataChoice? UserData { get; init; }

    /// <summary>
    /// Each scene's own memory ceiling in megabytes, by scene name: the game is killed once its private memory passes it; empty
    /// when the section sets none.
    /// </summary>
    public IReadOnlyDictionary<string, double> MemoryCeilings { get; init; } = ReadOnlyDictionary<string, double>.Empty;

    /// <summary>
    /// Each scene's declared setup steps, by scene name: the scene-wide list a partial run adds to the ones options.steps
    /// selects, and each step's own list, added only when the run selects that step. Which step a key names is resolved only on a
    /// partial run, so a key naming no step of its scene turns that scene red only then; empty when the section declares none.
    /// </summary>
    public IReadOnlyDictionary<string, ScratchSetup> Setup { get; init; } = ReadOnlyDictionary<string, ScratchSetup>.Empty;

    /// <summary>The patterns every scene's output must match a line of before it counts green; empty when the section sets none.</summary>
    public IReadOnlyList<ScratchPattern> Expect { get; init; } = [];

    /// <summary>
    /// Each scene's own patterns its output must match a line of, by scene name, judged after <see cref="Expect"/>'s; empty when
    /// the section sets none.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ScratchPattern>> ExpectFor { get; init; } =
        ReadOnlyDictionary<string, IReadOnlyList<ScratchPattern>>.Empty;

    /// <summary>The patterns of a project that sets none: Godot's own error lines and its leak warning at exit.</summary>
    public static readonly IReadOnlyList<ScratchPattern> DefaultPatterns =
    [
        new ScratchPattern(Compile(@"^SCRIPT ERROR|^ERROR:|ObjectDB instances? (was|were) leaked"), null),
    ];

    /// <summary>The section of a project that has none: no folder, and the default patterns.</summary>
    public static readonly ScratchProfile None = new(
        null,
        null,
        null,
        new Dictionary<string, ScratchPace>(),
        new Dictionary<string, ProfileCeilings>(),
        new Dictionary<string, string>(),
        DefaultPatterns
    );

    /// <summary>Whether <paramref name="seconds"/> is a pace: above 0 and at most <see cref="MaxPaceSeconds"/>.</summary>
    public static bool IsPace(double seconds) => seconds is > 0 and <= MaxPaceSeconds;

    /// <summary>Whether <paramref name="seconds"/> is a ceiling: above 0 and at most <see cref="MaxCeilingSeconds"/>.</summary>
    public static bool IsCeiling(double seconds) => seconds is > 0 and <= MaxCeilingSeconds;

    /// <summary>
    /// Whether <paramref name="megabytes"/> is a memory ceiling: at least <see cref="MinMemoryCeilingMegabytes"/> and at most
    /// <see cref="MaxMemoryCeilingMegabytes"/>.
    /// </summary>
    public static bool IsMemoryCeiling(double megabytes) => megabytes is >= MinMemoryCeilingMegabytes and <= MaxMemoryCeilingMegabytes;

    /// <summary>Whether <paramref name="parallel"/> is a number of scenes at once: from 1 to <see cref="MaxParallel"/>.</summary>
    public static bool IsParallel(int parallel) => parallel is >= 1 and <= MaxParallel;

    /// <summary>A pattern as the section takes it: case-sensitive, culture-invariant, with a one-second match timeout.</summary>
    /// <exception cref="ArgumentException">The pattern is not a valid regular expression.</exception>
    public static Regex Compile(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}

/// <summary>
/// A scene's or a step's pace in seconds and why it was set; the reason is null when the profile gave a bare number. A scene's
/// pace may carry the paces of some of its steps, keyed by a step's index or its name; a step's pace may be optional, which keeps a
/// key matching no step of the scene from a warning.
/// </summary>
internal sealed record ScratchPace(double Seconds, string? Reason)
{
    /// <summary>
    /// Whether a step's pace, marked "optional", may match no step of its scene without a warning; a scene's pace never carries it.
    /// </summary>
    public bool Optional { get; init; }

    /// <summary>The paces of single steps, keyed by a step's index or its name; empty when the profile sets none.</summary>
    public IReadOnlyDictionary<string, ScratchPace> Steps { get; init; } = ReadOnlyDictionary<string, ScratchPace>.Empty;

    /// <summary>Whether a scene's pace has "timeScale": 1, which keeps the scene's game at normal speed whatever options.timeScale says.</summary>
    public bool NormalSpeed { get; init; }

    /// <summary>
    /// A scene's "exitHold": the seconds waited after its last played step in place of that step's pace, counted as a pace after
    /// the last step is; null when the profile sets none, which waits that step's pace.
    /// </summary>
    public double? ExitHold { get; init; }

    /// <summary>
    /// A scene's or a step's "guard": the seconds of load-adjusted time an until step whose condition never holds is failed at, in
    /// place of the default hang guard; a step's replaces its scene's. Null when the profile sets none.
    /// </summary>
    public double? Guard { get; init; }
}

/// <summary>
/// A pattern a step's output line fails it by, or one a scene's output must match a line of, and why; the reason is null for a
/// bare string.
/// </summary>
internal sealed record ScratchPattern(Regex Regex, string? Reason);

/// <summary>
/// A program the project's <c>processes</c> section declares: the command and its arguments, the folder it runs in (null for
/// the project folder), the variables set over the server's environment, the line it may print before run_process returns
/// (null when it declares none), what it is, and the command run once before it starts (null when it declares none).
/// </summary>
internal sealed record ProcessProfile(
    string[] Command,
    string? Cwd,
    IReadOnlyDictionary<string, string> Env,
    ReadyProfile? Ready,
    string? Description,
    string[]? Prep = null
);

/// <summary>What a process declares it prints before run_process returns: the pattern's text, its compiled form and its timeout.</summary>
internal sealed record ReadyProfile(string Output, int TimeoutMs)
{
    /// <summary>The timeout a ready sets none for: 60000 ms.</summary>
    public const int DefaultTimeoutMs = 60000;

    /// <summary>The longest ready timeout: 600000 ms.</summary>
    public const int MaxTimeoutMs = 600000;

    /// <summary>Whether <paramref name="milliseconds"/> is a ready timeout: from 1 to <see cref="MaxTimeoutMs"/>.</summary>
    public static bool IsTimeout(int milliseconds) => milliseconds is >= 1 and <= MaxTimeoutMs;

    /// <summary>The pattern compiled as the section takes patterns: case-sensitive, culture-invariant, one-second match timeout.</summary>
    public required Regex Regex { get; init; }
}
