using PolyType;
using StreamJsonRpc;

namespace SharpIDE.MsBuildHost.Contracts;

[JsonRpcContract]
[GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IRpcBuildService
{
	Task<bool> Ping();
	Task<(BuildResultDto buildResultDto, Exception? Exception)> MsBuildAsync(string solutionOrProjectFilePath, BuildTypeDto buildType = BuildTypeDto.Build, CancellationToken cancellationToken = default);
	Task BeginWritingMsBuildOutputToSocket(string unixDomainSocketFilePath);
	Task<(string RuntimeVersion, string MsBuildSdkPath)> GetMsbuildInfoAsync();

	/// Restores, then builds the project with Build;ComputeRunArguments (TargetFramework set as a global property when given), returning the run properties from its state after the build
	Task<RunBuildResultDto> BuildProjectForRunAsync(string projectFilePath, string? targetFramework, CancellationToken cancellationToken = default);

	// Package references - these write project files, then restore, so they run as a build

	/// Makes every change, then restores the solution once. An add or update writes the version where the project's evaluation keeps it
	/// (its PackageReference, VersionOverride, Directory.Packages.props' PackageVersion, or a property the version names); a remove takes the project's own
	/// PackageReference, leaving a central PackageVersion, as other projects may use it.
	/// When restore fails, the changes whose packages its errors name are put back and the rest restored again - so one bad package doesn't sink the batch.
	Task<PackageReferenceBatchResultDto> ChangePackageReferencesAsync(string solutionFilePath, List<PackageReferenceChangeDto> changes, CancellationToken cancellationToken = default);
}
