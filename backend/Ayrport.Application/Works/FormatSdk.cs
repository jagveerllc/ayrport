using System.Text.Json.Nodes;

namespace Ayrport.Application.Works;

/// <summary>The SDK of the Ayrport format, for works that Ayrport puts together: one file, which goes into the work.</summary>
public static class FormatSdk
{
    public const string Name = "ayrport.js";

    public static string Text { get; } = Read();

    /// <summary>Says in the contents list under which license the file is.</summary>
    public static void Describe(JsonObject list)
    {
        if (list["files"] is not JsonArray files) list["files"] = files = [];
        if (files.All(file => (file as JsonObject)?["path"]?.ToString() != Name))
            files.Add(new JsonObject { ["path"] = Name, ["license"] = new JsonObject { ["spdx"] = "Apache-2.0" } });
    }

    private static string Read()
    {
        using var file = new StreamReader(typeof(FormatSdk).Assembly.GetManifestResourceStream(Name)!);
        return file.ReadToEnd();
    }
}
