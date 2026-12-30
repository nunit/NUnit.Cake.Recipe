// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#addin nuget:?package=Cake.Testing&version=6.3.0
#load ../recipe/*.cake
#load support/*.cake

// Keep this entry point separate from the recipe's build and publish targets.
var allowedTargets = new[] { "Harness", "Harness-Tests", "Harness-Smoke" };
if (CommandLineOptions.Targets.Values.Any(target => !allowedTargets.Contains(target)))
	throw new ArgumentException("Select --target=Harness, Harness-Tests or Harness-Smoke.");
if (CommandLineOptions.PackageVersion.Value != "1.0.0")
	throw new ArgumentException("Use --packageVersion=1.0.0 to avoid deriving a version from Git.");

BuildSettings.Initialize(Context, "Recipe Harness", "NUnit.Cake.Recipe", solutionFile: "Harness.sln");
BuildSettings.Packages.Add(new NuGetPackage("Harness.Unpublished", packageVersion: "1.0.0"));

Task("Harness-Tests").Does(() =>
{
	try { RunCases(); }
	finally
	{
		BuildSettings.Initialize(Context, "Recipe Harness", "NUnit.Cake.Recipe", solutionFile: "Harness.sln");
	}
});
Task("Harness-Smoke").Does(() =>
{
	var suite = new RecipeTestSuite(Context);
	suite.Add("real-cake/package-verification-and-failure", () => RunSmoke());
	suite.Add("real-cake/release-tool-startup", () => RunReleaseToolSmoke());
	suite.Add("real-git/detached-head-ancestry", () => RunAncestrySmoke());
	suite.Run("artifacts/smoke.xml");
});
Task("Harness").IsDependentOn("Harness-Tests").IsDependentOn("Harness-Smoke");

Build.Run();

void RunCases()
{
	var suite = new RecipeTestSuite(Context);
	var selectors = new[]
	{
		new RecipeSelector("stable", check => check.LatestStableRelease,
			package => package.LatestStableRelease, "2.0.0", false, false),
		new RecipeSelector("prerelease", check => check.LatestReleaseIncludingPreReleases,
			package => package.LatestReleaseIncludingPreReleases, "2.0.0-beta.1", true, false),
		new RecipeSelector("development", check => check.LatestDevBuild,
			package => package.LatestDevBuild, "2.0.0-dev.1", true, true)
	};
	foreach (var platform in new[] { PlatformFamily.Windows, PlatformFamily.Linux })
	{
		foreach (var selector in selectors)
		{
			string prefix = platform + "/" + selector.Name + "/";
			suite.Add(prefix + "construction-is-deferred", () =>
			{
				var fixture = new RecipeFixture(Context, platform);
				selector.Check(HasDependency(RecipeFixture.DependencyId));
				HarnessAssert.Equal(0, fixture.ProcessRunner.Results.Count, "lookup count");
			});
			suite.Add(prefix + "apply-resolves-exact-version-and-files", () =>
			{
				var fixture = new RecipeFixture(Context, platform);
				fixture.Respond(RecipeFixture.DependencyId + " " + selector.Version);
				fixture.Install(selector.Version, "lib/dependency.dll");
				fixture.Install("1.0.0");
				var check = selector.Check(HasDependency(RecipeFixture.DependencyId))
					.WithDirectory("lib").WithFile("lib/dependency.dll");
				HarnessAssert.True(check.ApplyTo(fixture.TestDirectory), "resolved package checks");
				HarnessAssert.Equal(1, fixture.ProcessRunner.Results.Count, "lookup count");
				AssertLookup(fixture, selector);
			});
			suite.Add(prefix + "resolved-version-rejects-older-installation", () =>
			{
				var fixture = new RecipeFixture(Context, platform);
				fixture.Respond(RecipeFixture.DependencyId + " " + selector.Version);
				fixture.Install("1.0.0");
				HarnessAssert.True(!selector.Check(HasDependency(RecipeFixture.DependencyId))
					.ApplyTo(fixture.TestDirectory), "older installed package must fail");
			});
			suite.Add(prefix + "lookup-selects-exact-id-and-source", () =>
			{
				var fixture = new RecipeFixture(Context, platform);
				fixture.Respond(RecipeFixture.DependencyId + ".Extras 99.0.0",
					RecipeFixture.DependencyId + " " + selector.Version);
				var result = selector.Package(new PackageReference(RecipeFixture.DependencyId));
				HarnessAssert.Equal(RecipeFixture.DependencyId, result.Id, "package id");
				HarnessAssert.Equal(selector.Version, result.Version, "package version");
				AssertLookup(fixture, selector);
			});
			// #130: failed latest lookups must not become unversioned checks,
			// or silently retain an originally pinned PackageReference version.
			foreach (bool unrelated in new[] { false, true })
			{
				string response = unrelated ? "unrelated-result" : "empty-result";
				foreach (string originalVersion in new[] { (string)null, "1.0.0" })
				{
					string pin = originalVersion == null ? "unversioned" : "originally-pinned";
					suite.Add(prefix + response + "/" + pin + "/lookup-aborts", () =>
					{
						var fixture = new RecipeFixture(Context, platform);
						fixture.Respond(unrelated ? new[] { RecipeFixture.DependencyId + ".Extras 99.0.0" } : new string[0]);
						HarnessAssert.Throws<InvalidOperationException>(() =>
							selector.Package(new PackageReference(RecipeFixture.DependencyId, originalVersion)), RecipeFixture.DependencyId);
						HarnessAssert.Equal(1, fixture.ProcessRunner.Results.Count, "lookup count");
					});
				}
				foreach (int installedCount in new[] { 0, 1, 2 })
				{
					suite.Add(prefix + response + "/installed-" + installedCount + "/check-aborts", () =>
					{
						var fixture = new RecipeFixture(Context, platform);
						fixture.Respond(unrelated ? new[] { RecipeFixture.DependencyId + ".Extras 99.0.0" } : new string[0]);
						for (int i = 0; i < installedCount; i++) fixture.Install("1.0." + i);
						var check = selector.Check(HasDependency(RecipeFixture.DependencyId));
						HarnessAssert.Throws<InvalidOperationException>(() => check.ApplyTo(fixture.TestDirectory), RecipeFixture.DependencyId);
					});
				}
			}
			suite.Add(prefix + "tool-failure-rejects-installed-fallback", () =>
			{
				var fixture = new RecipeFixture(Context, platform);
				fixture.Install("1.0.0");
				fixture.ProcessRunner.Process.SetExitCode(1);
				var check = selector.Check(HasDependency(RecipeFixture.DependencyId));
				HarnessAssert.Throws<CakeException>(() => check.ApplyTo(fixture.TestDirectory), "NuGet");
			});
		}
		suite.Add(platform + "/four-agent-checks-remain-deferred", () =>
		{
			var fixture = new RecipeFixture(Context, platform);
			foreach (string framework in new[] { "Net462", "Net80", "Net90", "Net100" })
			{
				var extension = new ExtensionSpecifier("NUnit.Extension." + framework + "PluggableAgent", null);
				// The deferred call-site form used in nunit-console #1944.
				HasDependency(extension.NuGetPackage).LatestStableRelease.WithDirectory("tools");
			}
			HarnessAssert.Equal(0, fixture.ProcessRunner.Results.Count, "lookup count");
		});
		suite.Add(platform + "/explicit-extension-selector-resolves", () =>
		{
			var fixture = new RecipeFixture(Context, platform);
			fixture.Respond(RecipeFixture.DependencyId + " 2.0.0");
			var extension = new ExtensionSpecifier(RecipeFixture.DependencyId, "harness-dependency", "1.0.0");
			var resolved = extension.LatestStableRelease;
			HarnessAssert.Equal("2.0.0", resolved.NuGetPackage.Version, "resolved NuGet version");
			HarnessAssert.Equal("harness-dependency", resolved.ChocoPackage.Id, "retained Chocolatey id");
			HarnessAssert.Equal("1.0.0", extension.Version, "original extension version");
			HarnessAssert.Equal(1, fixture.ProcessRunner.Results.Count, "lookup count");
		});
		foreach (int installedCount in new[] { 0, 1, 2 })
		{
			suite.Add(platform + "/unversioned/installed-" + installedCount, () =>
			{
				var fixture = new RecipeFixture(Context, platform);
				for (int i = 0; i < installedCount; i++) fixture.Install("1.0." + i);
				bool result = HasDependency(RecipeFixture.DependencyId).ApplyTo(fixture.TestDirectory);
				HarnessAssert.Equal(installedCount == 1, result, "unversioned check result");
				HarnessAssert.Equal(0, fixture.ProcessRunner.Results.Count, "lookup count");
			});
		}
		suite.Add(platform + "/verification-aborts-after-unresolved-latest", () =>
		{
			var fixture = new RecipeFixture(Context, platform);
			fixture.Respond();
			fixture.Install("1.0.0");
			var sentinel = new HarnessSentinelCheck();
			var package = new HarnessPackage(fixture.TestDirectory, new PackageCheck[]
			{
				HasDependency(RecipeFixture.DependencyId).LatestStableRelease, sentinel
			});
			HarnessAssert.Throws<InvalidOperationException>(() => package.VerifyPackage(), RecipeFixture.DependencyId);
			HarnessAssert.Equal(0, sentinel.Calls, "subsequent check count");
		});
	}
	AddReleaseCases(suite);
	AddDependencyCases(suite);
	AddPackageTestingCases(suite);
	AddRunnerCases(suite);
	suite.Run("artifacts/tests.xml");
}

// A tag or release run checks out a detached HEAD, so "on main" must come from ancestry.
// CheckRelease must find every problem before anything is pushed.
void AddReleaseCases(RecipeTestSuite suite)
{
	foreach (string branch in new[] { "main", "version3" })
		suite.Add("release/named-branch-is-main/" + branch, () =>
		{
			int lookups = 0;
			HarnessAssert.True(ReleasePolicy.IsMainBuild(branch, _ => { lookups++; return false; }), branch);
			HarnessAssert.Equal(0, lookups, "ancestry lookups for a named branch");
		});
	suite.Add("release/other-branch-is-not-main-even-if-merged", () =>
		HarnessAssert.True(!ReleasePolicy.IsMainBuild("feature", _ => true), "feature branch"));
	foreach (string branch in new[] { "main", "version3" })
		suite.Add("release/detached-head-on-" + branch + "-is-main", () =>
			HarnessAssert.True(ReleasePolicy.IsMainBuild(ReleasePolicy.DETACHED_HEAD, b => b == branch), branch));
	suite.Add("release/detached-head-elsewhere-is-not-main", () =>
		HarnessAssert.True(!ReleasePolicy.IsMainBuild(ReleasePolicy.DETACHED_HEAD, _ => false), "detached"));

	suite.Add("release/valid-release-has-no-problems", () =>
		HarnessAssert.Equal(0, ReleasePolicy.FindReleaseProblems(ValidRelease()).Count, "problem count"));
	AddProblemCase(suite, "not-public-release", f => f.IsPublicRelease = false, "public release");
	// The not-public problem says which condition failed.
	AddProblemCase(suite, "not-public/version-not-tagged-here",
		f => { f.IsPublicRelease = false; f.BranchTag = "1.1.0-3-gabc1234"; }, "isn't tagged on this commit");
	AddProblemCase(suite, "not-public/tag-arrived-before-main",
		f => { f.IsPublicRelease = false; f.IsMainBuild = false; }, "Push main before the tag");
	AddProblemCase(suite, "not-public/fractional-version",
		f => { f.IsPublicRelease = false; f.PackageVersion = f.BranchTag = "1.2.0-beta.1.4"; f.IsFractionalPreRelease = true; }, "is a fractional version");
	AddProblemCase(suite, "not-public/label-not-released",
		f => { f.IsPublicRelease = false; f.PackageVersion = f.BranchTag = "1.2.0-alpha.1"; }, "label alpha isn't one we release");
	AddProblemCase(suite, "missing-nuget-key", f => f.HasNuGetKey = false, "NUGET_API_KEY");
	AddProblemCase(suite, "missing-chocolatey-key", f => f.HasChocolateyKey = false, "CHOCO_API_KEY");
	AddProblemCase(suite, "missing-myget-key", f => f.HasMyGetKey = false, "MYGET_API_KEY");
	AddProblemCase(suite, "missing-github-token", f => f.HasGitHubToken = false, "GITHUB_ACCESS_TOKEN");
	AddProblemCase(suite, "milestone-with-open-issues", f => f.Milestone = new MilestoneInfo(2, 3), "open");
	// CreateDraftRelease needs the milestone and a closed issue in it, so check them before the build.
	AddProblemCase(suite, "missing-milestone", f => f.Milestone = null, "no milestone named 1.2.0");
	AddProblemCase(suite, "milestone-without-closed-issues", f => f.Milestone = new MilestoneInfo(0, 0), "closed issue");
	AddProblemCase(suite, "release-already-published", f => f.IsReleasePublished = true, "already published");
	suite.Add("release/keys-only-for-package-types-built", () =>
	{
		var facts = ValidRelease();
		facts.NeedsNuGetKey = facts.NeedsChocolateyKey = false;
		facts.HasNuGetKey = facts.HasChocolateyKey = false;
		HarnessAssert.Equal(0, ReleasePolicy.FindReleaseProblems(facts).Count, "problem count");
	});
	suite.Add("release/every-problem-is-reported", () =>
	{
		var facts = new ReleaseFacts { PackageVersion = "1.2.0", NeedsNuGetKey = true, NeedsChocolateyKey = true,
			Milestone = new MilestoneInfo(1, 0) };
		HarnessAssert.Equal(7, ReleasePolicy.FindReleaseProblems(facts).Count, "problem count");
	});

	const string milestones = "[{\"title\":\"1.2.0-beta.1\",\"open_issues\":1,\"closed_issues\":4}," +
		"{\"title\":\"1.2.0\",\"open_issues\":0,\"closed_issues\":7}]";
	suite.Add("release/milestone-found-by-exact-title", () =>
	{
		var milestone = ReleasePolicy.ParseMilestone(milestones, "1.2.0");
		HarnessAssert.True(milestone != null, "milestone found");
		HarnessAssert.Equal(0, milestone.OpenIssues, "open issues");
		HarnessAssert.Equal(7, milestone.ClosedIssues, "closed issues");
	});
	suite.Add("release/missing-milestone-is-null", () =>
		HarnessAssert.True(ReleasePolicy.ParseMilestone(milestones, "1.2") == null, "no milestone"));

	foreach (var (version, isPreRelease) in new[] { ("1.2.0-beta.3", true), ("1.2.0-rc.1", true), ("1.2.0", false) })
		suite.Add("release/draft-release-settings/" + version, () =>
		{
			var settings = ReleasePolicy.DraftReleaseSettings("Sample", new BuildVersion(Context, version));
			HarnessAssert.Equal("Sample " + version, settings.Name, "name");
			HarnessAssert.Equal(version, settings.Milestone, "milestone");
			HarnessAssert.Equal(isPreRelease, settings.Prerelease, "prerelease");
		});

	// A re-run after a partial failure must not fail on versions it already published.
	suite.Add("release/nuget-push-skips-duplicates", () =>
	{
		var settings = ReleasePolicy.NuGetPushSettings("key", "https://www.myget.org/F/nunit/api/v2");
		HarnessAssert.True(settings.SkipDuplicate, "skip duplicate");
		HarnessAssert.Equal("key", settings.ApiKey, "api key");
		HarnessAssert.Equal("https://www.myget.org/F/nunit/api/v2", settings.Source, "source");
	});
	foreach (var (pushUrl, queryBase) in new[]
	{
		("https://www.myget.org/F/nunit/api/v2", "https://www.myget.org/F/nunit/api/v2/"),
		("https://push.chocolatey.org/", "https://community.chocolatey.org/api/v2/")
	})
		suite.Add("release/chocolatey-existence-query/" + new Uri(pushUrl).Host, () =>
			HarnessAssert.Equal(queryBase + "Packages(Id='sample-package',Version='1.2.0-beta001')",
				ReleasePolicy.PackageQueryUrl(pushUrl, "sample-package", "1.2.0-beta001"), "query url"));

	foreach (var (file, id, version) in new[]
	{
		("nunit-extension-net80-pluggable-agent.4.1.6-beta001", "nunit-extension-net80-pluggable-agent", "4.1.6-beta001"),
		("NUnit.Extension.Net80PluggableAgent.4.1.6-beta.1", "NUnit.Extension.Net80PluggableAgent", "4.1.6-beta.1"),
		("nunit-console-runner.4.0.0", "nunit-console-runner", "4.0.0")
	})
		suite.Add("release/package-file-name/" + file, () =>
		{
			var (actualId, actualVersion) = ReleasePolicy.SplitPackageFileName(file);
			HarnessAssert.Equal(id, actualId, "id");
			HarnessAssert.Equal(version, actualVersion, "version");
		});

	// MyGet deletes unpinned pre-releases, and they can be pinned only from its web site.
	const string MYGET_PUSH_URL = "https://www.myget.org/F/nunit/api/v2";
	suite.Add("release/myget-pin-link", () =>
		HarnessAssert.Equal("https://www.myget.org/Package/PinPackage/nunit?packageType=nuget" +
			"&packageId=NUnit.Sample&packageVersion=1.2.0-beta.1&packageTitle=NUnit.Sample",
			ReleasePolicy.MyGetPinUrl(MYGET_PUSH_URL, "NUnit.Sample", "1.2.0-beta.1"), "pin link"));
	suite.Add("release/myget-pin-summary-lists-each-package", () =>
	{
		string summary = ReleasePolicy.PinSummary(MYGET_PUSH_URL,
			new[] { ("NUnit.Sample", "1.2.0-beta.1"), ("nunit-sample", "1.2.0-beta001") });
		var links = summary.Split('\n').Where(line => line.StartsWith("- ")).ToArray();
		HarnessAssert.Equal(2, links.Length, "link count");
		HarnessAssert.Equal("- [nunit-sample 1.2.0-beta001](" +
			ReleasePolicy.MyGetPinUrl(MYGET_PUSH_URL, "nunit-sample", "1.2.0-beta001") + ")", links[1], "second link");
	});
	foreach (var (isPublicRelease, isPreRelease, expected) in new[]
		{ (true, true, true), (true, false, false), (false, true, false) })
		suite.Add($"release/needs-pinning/public={isPublicRelease},prerelease={isPreRelease}", () =>
			HarnessAssert.Equal(expected, ReleasePolicy.NeedsPinning(isPublicRelease, isPreRelease), "needs pinning"));

	// Temporary: the workflows' key can't push all packages, so they are pushed by hand after a release.
	suite.Add("release/workflow-does-not-push-to-chocolatey", () =>
		HarnessAssert.True(!ReleasePolicy.PushesToChocolatey(isLocalBuild: false), "pushed by a workflow"));
	suite.Add("release/local-build-pushes-to-chocolatey", () =>
		HarnessAssert.True(ReleasePolicy.PushesToChocolatey(isLocalBuild: true), "pushed by a local build"));

	suite.Add("release/target-checks-before-publishing", () =>
	{
		var expected = new[] { "DumpSettings", "CheckRelease", "Build", "Test", "Package",
			"CheckDependencies", "CreateDraftRelease", "Publish", "CreateProductionRelease", "PublishRelease" };
		var actual = BuildTasks.ReleaseTask.Task.Dependencies.Select(d => d.Name).ToArray();
		HarnessAssert.Equal(string.Join(",", expected), string.Join(",", actual), "Release dependencies");
	});
	suite.Add("release/continuous-integration-stops-at-myget", () =>
	{
		var actual = BuildTasks.ContinuousIntegrationTask.Task.Dependencies.Select(d => d.Name).Last();
		HarnessAssert.Equal("PublishToMyGet", actual, "last CI dependency");
	});
}

void AddProblemCase(RecipeTestSuite suite, string name, Action<ReleaseFacts> spoil, string fragment)
{
	suite.Add("release/problem/" + name, () =>
	{
		var facts = ValidRelease();
		spoil(facts);
		var problems = ReleasePolicy.FindReleaseProblems(facts);
		HarnessAssert.Equal(1, problems.Count, "problem count");
		HarnessAssert.True(problems[0].Contains(fragment), "problem names " + fragment + ": " + problems[0]);
	});
}

ReleaseFacts ValidRelease() => new ReleaseFacts
{
	PackageVersion = "1.2.0",
	BranchTag = "1.2.0",
	IsPublicRelease = true,
	IsMainBuild = true,
	NeedsNuGetKey = true,
	HasNuGetKey = true,
	NeedsChocolateyKey = true,
	HasChocolateyKey = true,
	HasMyGetKey = true,
	HasGitHubToken = true,
	Milestone = new MilestoneInfo(0, 5)
};

void RunAncestrySmoke()
{
	var repo = MakeAbsolute(Directory("artifacts")).Combine("git-" + Guid.NewGuid().ToString("N"));
	try
	{
		EnsureDirectoryExists(repo);
		Git(repo, "init -q");
		Git(repo, "-c user.name=harness -c user.email=harness@example.invalid commit -q --allow-empty -m one");
		Git(repo, "update-ref refs/remotes/origin/main HEAD");
		Git(repo, "checkout -q --detach");
		HarnessAssert.True(ReleasePolicy.HeadIsOnRemoteBranch(Context, repo, "main"), "tagged commit on main");
		HarnessAssert.True(!ReleasePolicy.HeadIsOnRemoteBranch(Context, repo, "version3"), "missing branch");
		Git(repo, "-c user.name=harness -c user.email=harness@example.invalid commit -q --allow-empty -m two");
		HarnessAssert.True(!ReleasePolicy.HeadIsOnRemoteBranch(Context, repo, "main"), "commit not on main");
	}
	finally
	{
		if (DirectoryExists(repo)) DeleteDirectory(repo, new DeleteDirectorySettings { Recursive = true, Force = true });
	}
}

void Git(DirectoryPath repo, string arguments)
{
	int exitCode = StartProcess("git", new ProcessSettings { Arguments = arguments, WorkingDirectory = repo });
	if (exitCode != 0) throw new Exception("git " + arguments + " failed with exit code " + exitCode);
}

void AssertLookup(RecipeFixture fixture, RecipeSelector selector)
{
	string args = fixture.ProcessRunner.Results.Single().Args;
	HarnessAssert.True(args.StartsWith("list "), "NuGet list command");
	HarnessAssert.True(args.Contains("\"" + RecipeFixture.DependencyId + "\""), "requested id");
	HarnessAssert.Equal(selector.Prerelease, args.Contains("-Prerelease"), "prerelease option");
	HarnessAssert.Equal(selector.Development, args.Contains("https://www.myget.org/F/nunit/api/v3/index.json"), "development source");
	HarnessAssert.Equal(!selector.Development, args.Contains("https://www.nuget.org/api/v2/"), "production NuGet source");
	HarnessAssert.Equal(!selector.Development, args.Contains("https://community.chocolatey.org/api/v2/"), "production Chocolatey source");
}

void RunSmoke()
{
	var root = MakeAbsolute(Directory("artifacts")).Combine("smoke-" + Guid.NewGuid().ToString("N"));
	var subject = root.Combine("Harness.Subject.1.0.0");
	var dependency = root.Combine(RecipeFixture.DependencyId + ".2.0.0");
	try
	{
		EnsureDirectoryExists(subject.Combine("lib"));
		EnsureDirectoryExists(dependency);
		System.IO.File.WriteAllText(subject.CombineWithFilePath("payload.txt").FullPath, "fixture");
		System.IO.File.WriteAllText(subject.CombineWithFilePath("lib/example.dll").FullPath, "fixture");
		System.IO.File.WriteAllText(dependency.CombineWithFilePath("dependency.txt").FullPath, "fixture");
		var package = new HarnessPackage(subject, new PackageCheck[]
		{
			HasFile("payload.txt"), HasDirectory("lib").WithFile("example.dll"),
			HasDependency(RecipeFixture.DependencyId, "2.0.0").WithFile("dependency.txt")
		});
		package.VerifyPackage();
		DeleteFile(subject.CombineWithFilePath("payload.txt"));

		// Capture only the deliberately failing verification. Keep the real
		// filesystem and assert its diagnostic instead of printing a false alarm.
		var expectedLog = new Cake.Testing.FakeLog();
		var failureContext = new CakeContext(Context.FileSystem, Context.Environment,
			Context.Globber, expectedLog, Context.Arguments, Context.ProcessRunner,
			Context.Registry, Context.Tools, new CakeDataService(), Context.Configuration);
		BuildSettings.Initialize(failureContext, "Recipe Harness", "NUnit.Cake.Recipe", solutionFile: "Harness.sln");
		try
		{
			var missingPayload = new HarnessPackage(subject, new PackageCheck[] { HasFile("payload.txt") });
			HarnessAssert.Throws<Exception>(() => missingPayload.VerifyPackage(), "Verification failed!");
			var errors = expectedLog.Entries.Where(entry => entry.Level == Cake.Core.Diagnostics.LogLevel.Error).ToArray();
			HarnessAssert.Equal(1, errors.Length, "expected missing-file diagnostic count");
			HarnessAssert.True(errors[0].Message.Contains(
				"File " + subject.CombineWithFilePath("payload.txt") + " was not found."), "expected missing-file diagnostic");
		}
		finally
		{
			BuildSettings.Initialize(Context, "Recipe Harness", "NUnit.Cake.Recipe", solutionFile: "Harness.sln");
		}
		Information("Expected missing-file failure verified (payload.txt).");
	}
	finally
	{
		if (DirectoryExists(root)) DeleteDirectory(root, new DeleteDirectorySettings { Recursive = true });
	}
	HarnessAssert.True(!DirectoryExists(root), "smoke fixture cleanup");
}

void RunReleaseToolSmoke()
{
	var executable = Context.Tools.Resolve(IsRunningOnWindows()
		? "dotnet-gitreleasemanager.exe" : "dotnet-gitreleasemanager");
	HarnessAssert.True(executable != null, "Cake-installed GitReleaseManager tool was not found");
	using (var process = Context.ProcessRunner.Start(executable, new ProcessSettings
	{
		Arguments = "showconfig --no-logo",
		EnvironmentVariables = ReleaseManager.ToolEnvironment,
		RedirectStandardOutput = true,
		RedirectStandardError = true
	}))
	{
		process.WaitForExit();
		string output = string.Join(Environment.NewLine, process.GetStandardOutput());
		string error = string.Join(Environment.NewLine, process.GetStandardError());
		HarnessAssert.Equal(0, process.GetExitCode(), "release-tool startup: " + error);
		HarnessAssert.True(output.Contains("create:") && output.Contains("export:"), "release-tool configuration output");
		Information("Release-tool startup verified (read-only configuration).");
	}
}
