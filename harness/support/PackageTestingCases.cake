// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

void AddPackageTestingCases(RecipeTestSuite suite)
{
	// Extensions are given one version, but our Chocolatey packages use a different format for pre-releases
	foreach (var (version, chocoVersion) in new[]
	{
		("4.0.0", "4.0.0"), ("4.0.0-beta.1", "4.0.0-beta001"), ("4.0.1-alpha.0.4", "4.0.1-alpha000-004"),
		("4.0.0-beta001", "4.0.0-beta001"), (null, null)
	})
	{
		suite.Add("extension-version/chocolatey/" + (version ?? "none"), () =>
			HarnessAssert.Equal(chocoVersion, new ExtensionSpecifier("Some.Extension", "some-extension", version).ChocoPackage.Version, "version"));
		suite.Add("extension-version/nuget/" + (version ?? "none"), () =>
			HarnessAssert.Equal(version, new ExtensionSpecifier("Some.Extension", "some-extension", version).NuGetPackage.Version, "version"));
	}

	suite.Add("extension-version/dependency-check-finds-installed-chocolatey-package", () =>
	{
		var fixture = new RecipeFixture(Context, PlatformFamily.Windows);
		fixture.FileSystem.CreateDirectory(fixture.Packages.Combine("some-extension.4.0.0-beta001"));
		var extension = new ExtensionSpecifier("Some.Extension", "some-extension", "4.0.0-beta.1");
		HarnessAssert.True(HasDependencies(new[] { extension.ChocoPackage }).ApplyTo(fixture.TestDirectory), "dependency found");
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
