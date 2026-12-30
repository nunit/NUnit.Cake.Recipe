# NUnit.Cake.Recipe

NUnit.Cake.Recipe is a standard cake recipe used for NUnit projects. It is inspired by Cake.Recipe,
but is somewhat simpler in implementation, since it isn't intended for general use.

## Structure of the `build.cake` File

The following is an example of a simple `build.cake` file for a project which uses the recipe
to create a single package.

```
// Load the recipe
#load nuget:?package=NUnit.Cake.Recipe&version=1.4.0 // Note 1

// Initialize Build Settings
BuildSettings.Initialize(                            // Note 2
	context: Context,
	title: "Sample Application",
	githubRepository: "NUnit.Sample.Application");

// Define the package
BuildSettings.Packages.Add(new NuGetPackage(         // Note 3
	id: "NUnit.Sample.Application",
	source: "nuget/NUnit.Sample.Application.nuspec",
	checks: new PackageCheck[] {
		HasFiles(
			"LICENSE.txt", "README.md", "nunit.png",
			"lib/net8.0/nunit.sample.application.dll") }));

// Run the task selected by user or default task
Build.Run();                                         // Note 4
```

**NOTES:**

1. The `#load` statement loads `NUnit.Cake.Recipe`, specifying the version to use, 
   in this case version 1.4.0. You should always specify the recipe 
   version to avoid unpleasant surprises when the recipe is updated.

2. `BuildSettings.Initialize` sets the parameters which drive the build process. The example
   specifies only the three required arguments.

3. Define a single `nuget` package.

4. Run the selected target. This must be the last command in the file.

## Testing the recipe

The [source harness](harness/README.md) tests maintained recipe scripts directly,
with controlled package responses and a real Cake smoke target.

Run both through the standard recipe target:

```sh
dotnet tool restore
dotnet cake --target=Test
```

`BuildTestAndPackage` and `ContinuousIntegration` also run this target before
packaging. A failed harness or smoke test stops the sequence before publication.

## Releasing

`ContinuousIntegration` publishes to MyGet only. A public release is made by the
`Release` target, which a repository's `Release` workflow runs when a tag is pushed.
It builds, tests and packages the tagged version, creates a draft GitHub release from
the milestone, publishes the packages to MyGet, NuGet and Chocolatey, attaches them to
the release, closes the milestone and publishes the release.

For now, a release run by a workflow doesn't push packages to chocolatey.org, because the
key it uses can't push all of them. Everything else is done, and the log names the packages
left. To push them, check out the tag, run the `Package` target and then `PublishToChocolatey`,
with your own key in `CHOCO_API_KEY`.

MyGet deletes older pre-release versions that aren't pinned. When a `beta` or `rc` release
is pushed there, the workflow run's summary and the log give a link that pins each package.
A maintainer signed in to MyGet needs to open each one.

Before anything is pushed, `CheckRelease` stops the run, listing every problem, unless
the recipe's publishing policy treats the run as a public release (a stable, `beta` or `rc`
version, not fractional, tagged on a commit on `main`), the keys needed for the package
types being built are set, and the milestone named for the version has no open issues.
A missing milestone is reported by `CreateDraftRelease`, which also runs before publishing.

`CheckDependencies` then stops the run if anything the packages depend on isn't public,
again listing every problem. It covers assemblies included from other packages as well as
declared dependencies. NuGet dependencies must be on nuget.org. For now, a Chocolatey
dependency that isn't on chocolatey.org only gives a warning, so push those by hand before
the packages that need them. To check before tagging, run
`build --target=CheckDependencies --notest`, which builds the packages first.

Push the new tag on its own, for example `git push origin 2.0.0-beta.7`. The
workflow runs for every tag pushed, so `git push --tags` would start a release for
each local tag that isn't on GitHub yet.

The single-destination targets such as `PublishToNuGet` remain for recovery from a
desktop after a failed release.

## Workflow templates

[templates/github-actions](https://github.com/nunit/NUnit.Cake.Recipe/tree/main/templates/github-actions) holds the standard CI and Release
workflows for repositories that use this recipe, with notes on tailoring them.

## Supported Arguments

The recipe supports a number of standard command-line arguments. Additional arguments may be
supported directly by the user's `build.cake` file, but must not conflict with the built-in arguments.

#### --target, -t=TARGET
The name of the TARGET task to be run, e.g. Test. Default is "Build." For a list
of supported targets, use the Cake `--description` option.

#### --configuration, -c=CONFIG
The name of the configuration to build, test and/or package, e.g. Debug.
Defaults to Release.

#### --packageVersion=VERSION
Specifies the full package version, including any pre-release
suffix. This version is used directly instead of the default
version from the script or that calculated by GitVersion.
Note that all other versions (AssemblyVersion, etc.) are
derived from the package version.

NOTE: We can't use "version" since that's an argument to Cake itself.

#### --packageId, --id=ID
Specifies the id of a package for which packaging is to be performed.
If not specified, all ids are processed.

#### --packageType, --type=TYPE
Specifies the type package for which packaging is to be performed.
Valid values for TYPE are 'nuget', 'choco' and 'zip'.
If not specified, all types are processed.

#### --level, --lev=LEVEL
Specifies the level of package testing, which is normally set
automatically for different types of builds like CI, PR, etc.
Used by developers to test packages locally without creating
a PR or publishing the package. Defined levels are
  1. Normal CI tests run every time you build a package
  2. Adds more tests for PRs and Dev builds uploaded to MyGet
  3. Adds even more tests prior to publishing a release

#### --trace, --tr=LEVEL
Specifies the default trace level for this run. Values are Off,
Error, Warning, Info or Debug. Default is Off.

#### --nobuild, --nob
Indicates that the Build task should not be run even if other
tasks depend on it. The existing build is used instead.

#### --nopush, --nop
Indicates that no publishing or releasing should be done. If
publish or release targets are run, a message is displayed.

#### --usage
Displays a general help message. No targets are run.
