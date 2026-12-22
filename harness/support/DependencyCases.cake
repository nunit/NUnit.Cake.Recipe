// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

void AddDependencyCases(RecipeTestSuite suite)
{
	const string common = "NUnit.Common";
	var subject = new PackageVersionId(PackageType.NuGet, "Sample.Package", "1.2.0");
	PackageVersionId NuGet(string id, string version) => new PackageVersionId(PackageType.NuGet, id, version);
	PackageVersionId Choco(string id, string version) => new PackageVersionId(PackageType.Chocolatey, id, version);
	string Show(IEnumerable<PackageVersionId> ids) => string.Join(";", ids.Select(p => $"{p.Type} {p.Id} {p.Version}"));

	// Reading what was built

	suite.Add("dependencies/package-gives-nuspec-and-assembly-hashes", () =>
	{
		using var stream = new SIO.MemoryStream();
		using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
			foreach (var (name, text) in new[] { ("Sample.Package.nuspec", "<package/>"), ("tools/a.dll", "A"), ("tools/b.EXE", "B"), ("tools/readme.txt", "C") })
				using (var writer = new SIO.StreamWriter(zip.CreateEntry(name).Open()))
					writer.Write(text);
		stream.Position = 0;

		var packed = ReleaseDependencies.ReadPackage(subject, stream);
		HarnessAssert.Equal("<package/>", packed.Nuspec, "nuspec");
		HarnessAssert.Equal("a.dll,b.EXE", string.Join(",", packed.Assemblies.Select(a => a.FileName)), "assemblies");
		HarnessAssert.Equal(Sha256("A"), packed.Assemblies[0].Hash, "hash");
	});

	suite.Add("dependencies/assets-file-gives-assemblies-of-restored-packages", () =>
	{
		const string json = "{\"libraries\":{" +
			"\"NUnit.Common/4.0.0-beta.7.4\":{\"type\":\"package\",\"path\":\"nunit.common/4.0.0-beta.7.4\",\"files\":[\"lib/net462/nunit.common.dll\",\"LICENSE.txt\"]}," +
			"\"our.project/1.0.0\":{\"type\":\"project\",\"path\":\"../our.project.csproj\"}}," +
			"\"packageFolders\":{\"C:/cache/\":{}}}";
		var restored = ReleaseDependencies.ReadAssetsFile(json);
		HarnessAssert.Equal(1, restored.Count, "assembly count");
		HarnessAssert.Equal("NuGet NUnit.Common 4.0.0-beta.7.4", Show(new[] { restored[0].Package }), "package");
		HarnessAssert.Equal("C:/cache/nunit.common/4.0.0-beta.7.4/lib/net462/nunit.common.dll", restored[0].FilePath, "path");
	});

	// Declared dependencies

	foreach (var type in new[] { PackageType.NuGet, PackageType.Chocolatey })
		suite.Add("dependencies/declared/" + type, () =>
		{
			const string nuspec = "<package xmlns='http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd'><metadata><dependencies>" +
				"<dependency id='One' version='1.0.0' /><group targetFramework='net8.0'><dependency id='Two' version='2.0.0-beta.1' /></group>" +
				"</dependencies></metadata></package>";
			var found = ReleaseDependencies.FindDeclared(new PackedPackage(subject with { Type = type }, nuspec, new List<PackedAssembly>()));
			HarnessAssert.Equal($"{type} One 1.0.0;{type} Two 2.0.0-{(type == PackageType.Chocolatey ? "beta001" : "beta.1")}", Show(found.SelectMany(d => d.Sources)), "dependencies");
			HarnessAssert.True(found.All(d => d.UsedBy == "Sample.Package 1.2.0" && d.BundledAssembly == null), "used by, not bundled");
		});
	foreach (var (range, version) in new[] { ("1.0.0", "1.0.0"), ("[1.0.0]", "1.0.0"), ("[1.0.0, 2.0.0)", "1.0.0") })
		suite.Add("dependencies/declared-range/" + range, () =>
		{
			string nuspec = $"<package><metadata><dependencies><dependency id='One' version='{range}' /></dependencies></metadata></package>";
			var found = ReleaseDependencies.FindDeclared(new PackedPackage(subject, nuspec, new List<PackedAssembly>()));
			HarnessAssert.Equal("NuGet One " + version, Show(found.SelectMany(d => d.Sources)), "lowest version");
		});

	// Our Chocolatey packages are published as 4.0.0-beta001, but a nuspec may ask for 4.0.0-beta.1
	foreach (var (declared, published) in new[]
	{
		("4.0.0", "4.0.0"), ("4.0.0-beta.1", "4.0.0-beta001"), ("4.0.0-beta.102", "4.0.0-beta102"),
		("4.0.1-alpha.0.4", "4.0.1-alpha000-004"), ("4.0.0-beta001", "4.0.0-beta001"), ("1.0.0-beta-2", "1.0.0-beta-2")
	})
		suite.Add("dependencies/chocolatey-version/" + declared, () =>
		{
			string nuspec = $"<package><metadata><dependencies><dependency id='One' version='{declared}' /></dependencies></metadata></package>";
			var found = ReleaseDependencies.FindDeclared(new PackedPackage(subject with { Type = PackageType.Chocolatey }, nuspec, new List<PackedAssembly>()));
			HarnessAssert.Equal("Chocolatey One " + published, Show(found.SelectMany(d => d.Sources)), "published version");
		});

	// Bundled assemblies

	IList<ReleaseDependency> Bundled(string fileName, string content, params RestoredAssembly[] restored) =>
		ReleaseDependencies.FindBundled(
			new PackedPackage(subject, "", new[] { new PackedAssembly(fileName, Sha256(content)) }), restored,
			path => Sha256(path.StartsWith("old/") ? "old" : "new"));

	suite.Add("dependencies/bundled-assembly-is-traced-by-content", () =>
	{
		var found = Bundled("nunit.common.dll", "new",
			new RestoredAssembly(NuGet(common, "4.0.0-beta.7"), "old/NUnit.Common.dll"),
			new RestoredAssembly(NuGet(common, "4.0.0-beta.7.4"), "new/NUnit.Common.dll"));
		HarnessAssert.Equal(1, found.Count, "dependency count");
		HarnessAssert.Equal("NuGet NUnit.Common 4.0.0-beta.7.4", Show(found[0].Sources), "source");
		HarnessAssert.Equal("nunit.common.dll", found[0].BundledAssembly, "assembly");
	});
	suite.Add("dependencies/bundled-assembly-keeps-every-source", () =>
		HarnessAssert.Equal("NuGet NUnit.Common 4.0.0;NuGet Some.Agent 1.0.0", Show(Bundled("nunit.common.dll", "new",
			new RestoredAssembly(NuGet(common, "4.0.0"), "new/net462/nunit.common.dll"),
			new RestoredAssembly(NuGet(common, "4.0.0"), "new/net8.0/nunit.common.dll"),
			new RestoredAssembly(NuGet("Some.Agent", "1.0.0"), "new/agent/nunit.common.dll")).SelectMany(d => d.Sources)), "sources"));
	suite.Add("dependencies/untraceable-assembly-has-no-source", () =>
	{
		var found = Bundled("nunit.common.dll", "stale", new RestoredAssembly(NuGet(common, "4.0.0"), "new/nunit.common.dll"));
		HarnessAssert.Equal(1, found.Count, "dependency count");
		HarnessAssert.Equal(0, found[0].Sources.Count, "source count");
	});
	suite.Add("dependencies/our-own-assembly-is-not-a-dependency", () =>
		HarnessAssert.Equal(0, Bundled("nunit.engine.dll", "new", new RestoredAssembly(NuGet(common, "4.0.0"), "new/nunit.common.dll")).Count, "dependency count"));

	// Answers from the feeds

	const string index = "{\"versions\":[\"1.2.0\",\"4.0.0-beta.7\"]}";
	foreach (var (name, status, body, version, expected) in new[]
	{
		("listed", 200, index, "4.0.0-beta.7", FeedAnswer.Public),
		("listed-in-other-case", 200, index, "4.0.0-BETA.7", FeedAnswer.Public),
		("listed-with-more-digits", 200, index, "1.2", FeedAnswer.Public),
		("not-listed", 200, index, "4.0.0-beta.7.4", FeedAnswer.NotPublic),
		("no-such-package", 404, "", "1.2.0", FeedAnswer.NotPublic),
		("server-error", 503, "", "1.2.0", FeedAnswer.Unknown),
		("unreadable", 200, "<html/>", "1.2.0", FeedAnswer.Unknown)
	})
		suite.Add("dependencies/nuget-answer/" + name, () =>
			HarnessAssert.Equal(expected, ReleaseDependencies.ReadNuGetAnswer(status, body, version), "answer"));
	foreach (var (status, expected) in new[] { (200, FeedAnswer.Public), (404, FeedAnswer.NotPublic), (504, FeedAnswer.Unknown) })
		suite.Add("dependencies/chocolatey-answer/" + status, () =>
			HarnessAssert.Equal(expected, ReleaseDependencies.ReadChocolateyAnswer(status), "answer"));

	// The decision

	var nothingReleased = new PackageVersionId[0];
	ReleaseDependency Needs(params PackageVersionId[] sources) => new ReleaseDependency("Sample.Package 1.2.0", null, sources);
	void Expect(DependencyReport report, int problems, int warnings, params string[] fragments)
	{
		HarnessAssert.Equal(problems, report.Problems.Count, "problem count");
		HarnessAssert.Equal(warnings, report.Warnings.Count, "warning count");
		string text = string.Join("\n", report.Problems.Concat(report.Warnings));
		foreach (string fragment in fragments)
			HarnessAssert.True(text.Contains(fragment), $"names '{fragment}': {text}");
	}

	suite.Add("dependencies/check/public-dependency-is-fine", () =>
	{
		int asked = 0;
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet(common, "4.0.0")) }, nothingReleased, _ => { asked++; return FeedAnswer.Public; }, true), 0, 0);
		HarnessAssert.Equal(1, asked, "feed lookups");
	});
	suite.Add("dependencies/check/myget-only-dependency-is-a-problem", () =>
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet(common, "4.0.0-beta.7.4")) }, nothingReleased, _ => FeedAnswer.NotPublic, true),
			1, 0, "NUnit.Common 4.0.0-beta.7.4", "nuget.org", "Sample.Package 1.2.0"));
	suite.Add("dependencies/check/bundled-assembly-is-named", () =>
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet(common, "4.0.0-beta.7.4")) with { BundledAssembly = "nunit.common.dll" } },
			nothingReleased, _ => FeedAnswer.NotPublic, true), 1, 0, "NUnit.Common 4.0.0-beta.7.4", "nunit.common.dll"));
	suite.Add("dependencies/check/one-public-source-is-enough", () =>
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet("Some.Agent", "1.0.0-alpha.1"), NuGet("TestCentric.Metadata", "3.0.4")) },
			nothingReleased, p => p.Id == "TestCentric.Metadata" ? FeedAnswer.Public : FeedAnswer.NotPublic, true), 0, 0));
	suite.Add("dependencies/check/untraceable-assembly-is-a-problem", () =>
		Expect(ReleaseDependencies.Check(new[] { Needs() with { BundledAssembly = "nunit.common.dll" } },
			nothingReleased, _ => FeedAnswer.Public, true), 1, 0, "nunit.common.dll", "Sample.Package 1.2.0"));
	suite.Add("dependencies/check/unanswered-feed-is-a-problem", () =>
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet(common, "4.0.0")) }, nothingReleased, _ => FeedAnswer.Unknown, true),
			1, 0, "NUnit.Common 4.0.0", "Unable to check"));
	suite.Add("dependencies/check/package-in-the-same-release-is-fine", () =>
	{
		var sibling = NuGet("nunit.extensibility.api", "1.2.0");
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet("NUnit.Extensibility.Api", "1.2.0")) }, new[] { sibling }, _ => FeedAnswer.NotPublic, true), 0, 0);
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet("NUnit.Extensibility.Api", "1.1.0")) }, new[] { sibling }, _ => FeedAnswer.NotPublic, true), 1, 0);
	});
	suite.Add("dependencies/check/shared-dependency-is-reported-and-looked-up-once", () =>
	{
		int asked = 0;
		var needs = Needs(NuGet(common, "4.0.0-beta.7.4"));
		Expect(ReleaseDependencies.Check(new[] { needs, needs with { UsedBy = "Other.Package 1.2.0" } }, nothingReleased,
			_ => { asked++; return FeedAnswer.NotPublic; }, true), 1, 0, "Sample.Package 1.2.0", "Other.Package 1.2.0");
		HarnessAssert.Equal(1, asked, "feed lookups");
	});
	suite.Add("dependencies/check/package-is-named-once-with-all-its-assemblies", () =>
	{
		var needs = Needs(NuGet(common, "4.0.0-beta.7.4"));
		Expect(ReleaseDependencies.Check(new[] { needs, needs with { BundledAssembly = "b.dll" }, needs with { BundledAssembly = "a.dll" }, needs with { BundledAssembly = "a.dll" } },
			nothingReleased, _ => FeedAnswer.NotPublic, true), 1, 0, "Used by Sample.Package 1.2.0 (includes a.dll, b.dll).");
	});
	suite.Add("dependencies/check/every-problem-is-reported", () =>
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet("One", "1.0.0")), Needs(NuGet("Two", "2.0.0")) },
			nothingReleased, _ => FeedAnswer.NotPublic, true), 2, 0, "One 1.0.0", "Two 2.0.0"));
	foreach (var answer in new[] { FeedAnswer.NotPublic, FeedAnswer.Unknown })
	{
		var needsAgent = new[] { Needs(Choco("nunit-extension-net80-pluggable-agent", "4.1.6-beta001")) };
		suite.Add("dependencies/check/chocolatey-when-required/" + answer, () =>
			Expect(ReleaseDependencies.Check(needsAgent, nothingReleased, _ => answer, true), 1, 0, "4.1.6-beta001", "chocolatey.org"));
		// Temporary, while workflow releases don't push to chocolatey.org
		suite.Add("dependencies/check/chocolatey-only-warns-while-pushed-by-hand/" + answer, () =>
			Expect(ReleaseDependencies.Check(needsAgent, nothingReleased, _ => answer, false), 0, 1, "4.1.6-beta001", "chocolatey.org"));
	}
	suite.Add("dependencies/check/nuget-still-stops-while-chocolatey-only-warns", () =>
		Expect(ReleaseDependencies.Check(new[] { Needs(NuGet(common, "4.0.0-beta.7.4")) }, nothingReleased, _ => FeedAnswer.NotPublic, false), 1, 0));
}

string Sha256(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
