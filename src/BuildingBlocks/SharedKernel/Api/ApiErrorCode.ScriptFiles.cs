namespace Evidgate.BuildingBlocks.SharedKernel.Api;

/// <summary>The codes of the files a generated script stores.</summary>
public static partial class ApiErrorCode
{
    /// <summary>409: the generated script already stores a file of this kind with these bytes.</summary>
    public const string ArtifactAlreadyStored = "artifact_already_stored";

    /// <summary>409: the generated script already holds as many files as it may.</summary>
    public const string ScriptFileLimit = "script_file_limit";
}
