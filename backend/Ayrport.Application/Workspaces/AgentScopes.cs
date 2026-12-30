namespace Ayrport.Application.Workspaces;

/// <summary>What a person allows an API key or a connected assistant to do, in one workspace.</summary>
public static class AgentScopes
{
    public const string Read = "ayrport.read";
    public const string Write = "ayrport.write";
    public const string Project = "ayrport.project";
    public const string Publish = "ayrport.publish";

    /// <summary>The first is part of every key.</summary>
    public static readonly string[] All = [Read, Write, Project, Publish];

    /// <summary>The most that something acting for this member may do now, whatever they allowed it.</summary>
    public static string[] For(WorkspaceView member) =>
        member is { CanPublish: true, Role: "Owner" or "Admin" or "Member" } ? All : [Read];
}
