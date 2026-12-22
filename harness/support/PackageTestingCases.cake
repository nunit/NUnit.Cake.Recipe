// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

void AddPackageTestingCases(RecipeTestSuite suite)
{
	// Both packages of an extension have the same version, in the format each feed uses

	ExtensionSpecifier Extension(string version) => new ExtensionSpecifier("Some.Extension", "some-extension", version);

	foreach (var (version, chocoVersion) in new[]
	{
		("4.0.0", "4.0.0"), ("4.0.0-beta.1", "4.0.0-beta001"), ("4.0.0-beta.102", "4.0.0-beta102"), ("4.0.1-alpha.0.4", "4.0.1-alpha000-004"),
		("4.0.0-beta001", "4.0.0-beta001"), ("4.0.0-beta-2", "4.0.0-beta-2"), (null, null)
	})
		suite.Add("extension-version/" + (version ?? "none"), () =>
		{
			foreach (var extension in new[] { Extension(version), Extension("9.9.9").SetVersion(version) })
			{
				HarnessAssert.Equal(version, extension.NuGetPackage.Version, "NuGet version");
				HarnessAssert.Equal(chocoVersion, extension.ChocoPackage.Version, "Chocolatey version");
			}
		});

	suite.Add("extension-version/latest-release-in-both-formats", () =>
	{
		var fixture = new RecipeFixture(Context, PlatformFamily.Windows);
		fixture.Respond("Some.Extension 2.0.0-beta.1");
		var latest = Extension("1.0.0").LatestReleaseIncludingPreReleases;
		HarnessAssert.Equal("2.0.0-beta.1", latest.NuGetPackage.Version, "NuGet version");
		HarnessAssert.Equal("2.0.0-beta001", latest.ChocoPackage.Version, "Chocolatey version");
	});

	foreach (var (installed, found) in new[] { ("4.0.0-beta001", true), ("4.0.0-beta002", false) })
		suite.Add("extension-version/dependency-check-with-installed/" + installed, () =>
		{
			var fixture = new RecipeFixture(Context, PlatformFamily.Windows);
			fixture.FileSystem.CreateDirectory(fixture.Packages.Combine("some-extension." + installed));
			HarnessAssert.Equal(found, HasDependencies(new[] { Extension("4.0.0-beta.1").ChocoPackage }).ApplyTo(fixture.TestDirectory), "dependency found");
		});

	suite.Add("extension-version/install-uses-each-format", () =>
	{
		var fixture = new RecipeFixture(Context, PlatformFamily.Windows);
		fixture.ProcessRunner.Installable = new[] { "4.0.0-beta.1", "4.0.0-beta001" };
		Extension("4.0.0-beta.1").NuGetPackage.Install("C:/harness/install/");
		Extension("4.0.0-beta.1").ChocoPackage.Install("C:/harness/install/");
		HarnessAssert.Equal("4.0.0-beta.1,4.0.0-beta001", string.Join(",", fixture.ProcessRunner.InstallRequests), "versions requested");
	});

	// These use real directories, because the lookup does

	void WithTempDirectory(Action<string> test)
	{
		string root = SIO.Path.Combine(SIO.Path.GetTempPath(), "recipe-harness-" + Guid.NewGuid().ToString("N"));
		SIO.Directory.CreateDirectory(root);
		try { test(root); }
		finally { SIO.Directory.Delete(root, true); }
	}
	string Expected(params string[] parts) => SIO.Path.GetFullPath(SIO.Path.Combine(parts));

	foreach (string location in new[] { "beside-project", "beside-parent" })
		suite.Add("local-packages/found-" + location, () => WithTempDirectory(root =>
		{
			string project = SIO.Path.Combine(root, "workspace", "project") + "/";
			SIO.Directory.CreateDirectory(project);
			string expected = location == "beside-project" ? Expected(root, "workspace", "LocalPackages") : Expected(root, "LocalPackages");
			SIO.Directory.CreateDirectory(expected);
			HarnessAssert.Equal(expected, BuildSettings.FindLocalPackagesDirectory(project), "directory");
		}));
	suite.Add("local-packages/default-is-beside-project", () => WithTempDirectory(root =>
	{
		string project = SIO.Path.Combine(root, "workspace", "project") + "/";
		SIO.Directory.CreateDirectory(project);
		HarnessAssert.Equal(Expected(root, "workspace", "LocalPackages"), BuildSettings.FindLocalPackagesDirectory(project), "directory");
		HarnessAssert.True(!SIO.Directory.Exists(Expected(root, "workspace", "LocalPackages")), "lookup creates nothing");
	}));
}
