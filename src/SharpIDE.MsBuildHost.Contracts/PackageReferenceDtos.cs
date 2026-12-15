namespace SharpIDE.MsBuildHost.Contracts;

/// One package reference change in a batch: the package added to the project, or moved to Version where it references it already - or removed from it when Version is null
public sealed record PackageReferenceChangeDto(string ProjectFilePath, string PackageId, string? Version);

/// How one change of a batch went. A failed change's edits have been put back.
/// Errors are MSBuild/NuGet's own errors from restore (e.g. NU1202 - the package doesn't support a target framework) that name the change's package - or every error restore logged, when none could be pinned on a package.
public sealed record PackageReferenceChangeOutcomeDto(string ProjectFilePath, string PackageId, bool Success, string? Error, List<string> Errors);

/// The outcome of each change, in the order they were given.
/// ChangedFiles are the project files (csproj, Directory.Packages.props, Directory.Build.props...) the batch wrote, including any put back afterwards - their evaluations are stale either way.
public sealed record PackageReferenceBatchResultDto(List<PackageReferenceChangeOutcomeDto> Outcomes, List<string> ChangedFiles);
