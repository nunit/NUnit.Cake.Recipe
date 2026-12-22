// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

/// <summary>A package whose tests run in a temporary directory. It is never built or installed.</summary>
public sealed class RunnerCasePackage : PackageDefinition
{
	private readonly string _root;

	public RunnerCasePackage(PackageType type, string root, IPackageTestRunner[] runners, params PackageTest[] tests)
		: base(type, "Harness.Subject", packageVersion: "1.0.0", testRunners: runners, tests: tests) => _root = root;

	public override string PackageFileName => "Harness.Subject.1.0.0.nupkg";
	public override string PackageInstallDirectory => _root + "/install/";
	public override string PackageResultDirectory => _root + "/results/";
	public override string ExtensionInstallDirectory => _root + "/install/";
	public override void BuildPackage() => throw new NotSupportedException();
	protected override bool IsRemovableExtension(string dirName) => false;

	public string Summary => SIO.File.ReadAllText(PackageResultDirectory + "PackageTestSummary.txt");
}

/// <summary>Stands in for a runner: writes the result file it is given, if any, and returns a code.</summary>
public sealed class FakeRunner : IPackageTestRunner
{
	private readonly string _result;
	private readonly int _returnCode;

	public FakeRunner(string version, string result, int returnCode, string output = null)
	{
		Version = version;
		_result = result;
		_returnCode = returnCode;
		Output = output;
	}

	public string PackageId => "Fake.Runner";
	public string Version { get; }
	public string Output { get; }
	public int Calls { get; private set; }

	public int RunPackageTest(string arguments, bool redirectOutput = false)
	{
		Calls++;
		if (_result != null)
			WriteResult(arguments, _result);
		return _returnCode;
	}

	public static void WriteResult(string arguments, string result)
	{
		string directory = arguments.Substring(arguments.IndexOf("--work=") + 7).Split(' ')[0];
		string[] parts = result.Split(':');
		string label = parts.Length > 1 ? $" label='{parts[1]}'" : "";
		SIO.File.WriteAllText(directory + "TestResult.xml", $"<test-run result='{parts[0]}'{label} total='1' />");
	}
}

/// <summary>The dotnet tool runner, recording calls in place of installing and running it.</summary>
public sealed class FakeDotNetToolRunner : NUnit4DotNetRunner, IPackageTestRunner
{
	public FakeDotNetToolRunner() : base("NUnit.ConsoleRunner.NetCore", "4.0.0") { }

	public int Installs { get; private set; }
	public int Calls { get; private set; }

	public override void Install(DirectoryPath installDirectory)
	{
		Installs++;
		InstallDirectory = installDirectory.Combine("tool");
		Context.EnsureDirectoryExists(InstallDirectory);
	}

	public new int RunPackageTest(string arguments, bool redirectOutput = false)
	{
		Calls++;
		FakeRunner.WriteResult(arguments, "Passed");
		return 0;
	}
}

void AddRunnerCases(RecipeTestSuite suite)
{
	const string toolId = "NUnit.ConsoleRunner.NetCore";
	const string startFailure = "The application to execute does not exist";

	// Installing the dotnet tool runner

	RecipeFixture ToolFixture(string installedVersion)
	{
		var fixture = new RecipeFixture(Context, PlatformFamily.Windows);
		var tools = fixture.Environment.WorkingDirectory.Combine("tools");
		foreach (string file in new[]
		{
			"nunit.exe", $".store/nunit.consolerunner.netcore/{installedVersion}/nunit.engine.dll", ".store/gitversion.tool/5.12.0/GitVersion.Tool.nupkg"
		})
		{
			fixture.FileSystem.CreateDirectory(tools.CombineWithFilePath(file).GetDirectory());
			fixture.FileSystem.CreateFile(tools.CombineWithFilePath(file));
		}
		return fixture;
	}

	suite.Add("dotnet-runner/install-copies-only-its-own-tool", () =>
	{
		var fixture = ToolFixture("4.0.0-beta.5");
		new NUnit4DotNetRunner(toolId, "4.0.0-beta.5").Install(fixture.Packages);

		var installed = fixture.Packages.Combine(toolId + ".4.0.0-beta.5");
		bool Exists(string file) => fixture.FileSystem.GetFile(installed.CombineWithFilePath(file)).Exists;
		HarnessAssert.True(Exists("nunit.exe"), "command is installed");
		HarnessAssert.True(Exists(".store/nunit.consolerunner.netcore/4.0.0-beta.5/nunit.engine.dll"), "tool is where the command looks for it");
		HarnessAssert.True(!fixture.FileSystem.GetDirectory(installed).GetFiles("*", SearchScope.Recursive).Any(f => f.Path.FullPath.Contains("gitversion")), "no other tool is copied");
	});
	foreach (string installedVersion in new[] { "4.0.0-beta.4", null })
		suite.Add("dotnet-runner/install-needs-the-version-asked-for/" + (installedVersion ?? "none"), () =>
		{
			var fixture = installedVersion == null ? new RecipeFixture(Context, PlatformFamily.Windows) : ToolFixture(installedVersion);
			HarnessAssert.Throws<InvalidOperationException>(() => new NUnit4DotNetRunner(toolId, "4.0.0-beta.5").Install(fixture.Packages),
				"NUnit.ConsoleRunner.NetCore 4.0.0-beta.5");
		});

	// Running package tests, in a real directory because result files are read directly

	PackageTest Test(string expectedResult = "Passed", int returnCode = 0, string output = null) => new PackageTest(1, "Sample")
	{
		Arguments = "sample.dll",
		ExpectedReturnCode = returnCode,
		ExpectedResult = expectedResult == null ? null : new ExpectedResult(expectedResult),
		ExpectedOutput = output == null ? null : new OutputCheck[] { Contains(output) }
	};

	// Runs the tests, returning the summary. Fails unless the outcome is the expected one.
	void RunTests(PackageType type, bool succeeds, IPackageTestRunner[] runners, PackageTest[] tests, Action<string> check = null)
	{
		BuildSettings.Initialize(Context, "Recipe Harness", "NUnit.Cake.Recipe", solutionFile: "Harness.sln");
		string root = SIO.Path.Combine(SIO.Path.GetTempPath(), "recipe-harness-" + Guid.NewGuid().ToString("N")).Replace('\\', '/');
		SIO.Directory.CreateDirectory(root + "/install");
		try
		{
			var package = new RunnerCasePackage(type, root, runners, tests);
			string failure = null;
			try { package.RunPackageTests(); }
			catch (Exception ex) { failure = ex.Message; }
			HarnessAssert.Equal(succeeds ? null : "One or more package tests had errors!", failure, "outcome");
			check?.Invoke(package.Summary);
		}
		finally { SIO.Directory.Delete(root, true); }
	}
	void Run(bool succeeds, PackageTest test, params IPackageTestRunner[] runners) =>
		RunTests(PackageType.NuGet, succeeds, runners, new[] { test });

	suite.Add("package-test/passes-with-expected-result", () =>
		Run(true, Test(), new FakeRunner("1", "Passed", 0), new FakeRunner("2", "Passed", 0)));
	suite.Add("package-test/runner-that-does-not-start-is-an-error", () =>
	{
		var last = new FakeRunner("3", "Passed", 0);
		RunTests(PackageType.NuGet, false, new IPackageTestRunner[] { new FakeRunner("1", "Passed", 0), new FakeRunner("2", null, -2147450730), last },
			new[] { Test() }, summary =>
			{
				HarnessAssert.True(summary.Contains("Fake.Runner 2") && summary.Contains("No result file") && summary.Contains("-2147450730"), "names the runner and its code: " + summary);
				HarnessAssert.Equal(2, summary.Split("SUCCESS:").Length - 1, "other runners succeed");
			});
		HarnessAssert.Equal(1, last.Calls, "calls to the next runner");
	});
	suite.Add("package-test/result-from-earlier-runner-is-not-used", () =>
		Run(false, Test(), new FakeRunner("1", "Passed", 0), new FakeRunner("2", null, 0)));
	suite.Add("package-test/negative-code-is-fine-with-expected-result", () =>
		Run(true, Test("Failed:Invalid"), new FakeRunner("1", "Failed:Invalid", -2)));
	suite.Add("package-test/negative-code-without-a-result-is-an-error", () =>
		Run(false, Test(null, output: startFailure), new FakeRunner("1", null, -1, startFailure + "\r\n")));
	suite.Add("package-test/failed-test-count-is-fine-when-only-output-is-checked", () =>
		Run(true, Test(null, output: "Sample"), new FakeRunner("1", null, 3, "Sample\r\n")));
	suite.Add("package-test/declared-code-matches", () => Run(true, Test(null, returnCode: -1), new FakeRunner("1", null, -1)));
	foreach (int code in new[] { 0, -100 })
		suite.Add("package-test/declared-code-does-not-match/" + code, () => Run(false, Test(null, returnCode: -1), new FakeRunner("1", null, code)));

	foreach (var (output, count) in new[] { ("Sample", 1), ("Sample Sample", 2), ("Sample\r\n", 1) })
		suite.Add("output-check/counts-text-at-the-end/" + output.Trim().Length + "-of-" + output.Length, () =>
			HarnessAssert.True(Contains("Sample", exactly: count).Matches(output), $"finds {count}"));

	// No user can have the dotnet tool with Chocolatey extensions, so it doesn't run those tests

	suite.Add("dotnet-runner/runs-nuget-package-tests", () =>
	{
		var tool = new FakeDotNetToolRunner();
		Run(true, Test(), tool);
		HarnessAssert.Equal(1, tool.Calls, "calls");
	});
	suite.Add("dotnet-runner/skipped-for-chocolatey-package-tests", () =>
	{
		var tool = new FakeDotNetToolRunner();
		var other = new FakeRunner("1", "Passed", 0);
		RunTests(PackageType.Chocolatey, true, new IPackageTestRunner[] { tool, other }, new[] { Test() }, summary =>
			HarnessAssert.True(summary.Contains("Skipped") && summary.Contains(toolId), "summary says so: " + summary));
		HarnessAssert.Equal("0,0,1", $"{tool.Installs},{tool.Calls},{other.Calls}", "tool installs, tool calls, other calls");
	});
	suite.Add("dotnet-runner/skipped-when-set-by-a-chocolatey-package-test", () =>
	{
		var tool = new FakeDotNetToolRunner();
		var test = Test();
		test.TestRunner = tool;
		RunTests(PackageType.Chocolatey, true, new IPackageTestRunner[] { new FakeRunner("1", "Passed", 0) }, new[] { test }, summary =>
			HarnessAssert.True(summary.Contains("Skipped") && summary.Contains(toolId), "summary says so: " + summary));
		HarnessAssert.Equal("0,0", $"{tool.Installs},{tool.Calls}", "tool installs, tool calls");
	});
}
