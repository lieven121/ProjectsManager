using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProjectsManager.Core.Models;

/// <summary>Contents of .projectsmanager.json (team, in the repo) and .projectsmanager.local.json (personal).</summary>
public sealed class ProjectConfig
{
    public List<ScriptDef> Scripts { get; set; } = [];

    /// <summary>Versioning settings. JSON <c>false</c> turns the Release tab off.</summary>
    [JsonConverter(typeof(VersionConfigConverter))]
    public VersionConfig? Version { get; set; }

    public string? NotesPath { get; set; }

    public string? Customer { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Scripts.Count == 0 && Version == null && NotesPath == null && Customer == null;

    /// <summary>Local settings over team settings: same-named scripts are replaced, objects merge per field.</summary>
    public static ProjectConfig Merge(ProjectConfig? team, ProjectConfig? local)
    {
        team ??= new ProjectConfig();
        if (local == null) return team;
        var scripts = team.Scripts.ToList();
        foreach (var s in local.Scripts)
        {
            var i = scripts.FindIndex(x => string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) scripts[i] = s with { Local = true };
            else scripts.Add(s with { Local = true });
        }
        return new ProjectConfig
        {
            Scripts = scripts,
            Version = VersionConfig.Merge(team.Version, local.Version),
            NotesPath = local.NotesPath ?? team.NotesPath,
            Customer = local.Customer ?? team.Customer,
        };
    }
}

public enum ScriptOutput
{
    Terminal,
    App,
}

public sealed record ScriptDef
{
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";

    /// <summary>Folder relative to the project root; empty is the root.</summary>
    public string? Cwd { get; init; }

    public ScriptOutput Output { get; init; } = ScriptOutput.Terminal;

    /// <summary>Ask before running (for scripts that change databases or files).</summary>
    public bool Confirm { get; init; }

    /// <summary>Also show as a button in the project header.</summary>
    public bool Pinned { get; init; }

    /// <summary>Set when the script comes from the local file; not saved.</summary>
    [JsonIgnore]
    public bool Local { get; init; }
}

public sealed class VersionConfig
{
    [JsonIgnore]
    public bool Disabled { get; set; }

    public string? TagPrefix { get; set; }
    public string? MainBranch { get; set; }

    /// <summary>Files holding the version: package.json, Directory.Build.props, *.csproj (relative paths).</summary>
    public List<string>? Files { get; set; }

    public ReleaseNotesConfig? ReleaseNotes { get; set; }

    public static VersionConfig? Merge(VersionConfig? team, VersionConfig? local)
    {
        if (local == null) return team;
        if (team == null || local.Disabled) return local;
        return new VersionConfig
        {
            Disabled = team.Disabled,
            TagPrefix = local.TagPrefix ?? team.TagPrefix,
            MainBranch = local.MainBranch ?? team.MainBranch,
            Files = local.Files ?? team.Files,
            ReleaseNotes = local.ReleaseNotes ?? team.ReleaseNotes,
        };
    }
}

public sealed class ReleaseNotesConfig
{
    /// <summary>Folder relative to the project root, e.g. ReleaseNotes.</summary>
    public string? Folder { get; set; }

    /// <summary>File name per release; {version} is the version without prefix, {tag} the full tag.</summary>
    public string? FileName { get; set; }

    /// <summary>Subfolder of <see cref="Folder"/> with one fragment per branch.</summary>
    public string? Unreleased { get; set; }
}

internal sealed class VersionConfigConverter : JsonConverter<VersionConfig?>
{
    public override VersionConfig? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null: return null;
            case JsonTokenType.False: return new VersionConfig { Disabled = true };
            case JsonTokenType.True: return new VersionConfig();
            default:
                var copy = new JsonSerializerOptions(options);
                copy.Converters.Remove(this);
                return JsonSerializer.Deserialize<VersionConfigDto>(ref reader, copy)?.ToConfig();
        }
    }

    public override void Write(Utf8JsonWriter writer, VersionConfig? value, JsonSerializerOptions options)
    {
        if (value == null) { writer.WriteNullValue(); return; }
        if (value.Disabled) { writer.WriteBooleanValue(false); return; }
        JsonSerializer.Serialize(writer, VersionConfigDto.From(value), options);
    }

    // Plain shape without the converter attribute, to avoid recursion.
    private sealed class VersionConfigDto
    {
        public string? TagPrefix { get; set; }
        public string? MainBranch { get; set; }
        public List<string>? Files { get; set; }
        public ReleaseNotesConfig? ReleaseNotes { get; set; }

        public VersionConfig ToConfig() => new() { TagPrefix = TagPrefix, MainBranch = MainBranch, Files = Files, ReleaseNotes = ReleaseNotes };

        public static VersionConfigDto From(VersionConfig c) => new() { TagPrefix = c.TagPrefix, MainBranch = c.MainBranch, Files = c.Files, ReleaseNotes = c.ReleaseNotes };
    }
}
