public static class ReleaseManager
{
	private static ICakeContext _context;
	
	static ReleaseManager()
	{
		_context = BuildSettings.Context;
	}

	/// <summary>
	/// Allows the pinned GitReleaseManager tool to run when only a newer major
	/// runtime is installed. Apply only to that tool's child process.
	/// </summary>
	internal static IDictionary<string, string> ToolEnvironment => new Dictionary<string, string>
	{
		{ "DOTNET_ROLL_FORWARD", "Major" }
	};

	public static void Publish()
	{
		bool hadErrors = false;
		bool pushesToChocolatey = ReleasePolicy.PushesToChocolatey(BuildSettings.IsLocalBuild);
		var leftForChocolatey = new List<string>();
		var pushedToMyGet = new List<(string id, string version)>();

		foreach (var package in BuildSettings.SelectedPackages)
		{
			string packageName = $"{package.PackageId}.{package.PackageVersion}.nupkg";
            string packagePath = SIO.Path.Combine(BuildSettings.PackageDirectory, packageName);

            bool isNuGet = package.PackageType == PackageType.NuGet;
            bool isChocolatey = package.PackageType == PackageType.Chocolatey;
			bool isEither = isNuGet | isChocolatey;

            bool publishToMyGet = BuildSettings.IsPublishToMyGetEnabled &&
				(package.PackageType == PackageType.NuGet || package.PackageType == PackageType.Chocolatey);
			bool publishToNuGet = BuildSettings.IsPublishToNuGetEnabled && package.PackageType == PackageType.NuGet;
			bool isForChocolatey = BuildSettings.IsPublishToChocolateyEnabled && package.PackageType == PackageType.Chocolatey;
			bool publishToChocolatey = isForChocolatey && pushesToChocolatey;
			if (isForChocolatey && !pushesToChocolatey)
				leftForChocolatey.Add(packageName);
			bool addToLocalFeed = (package.PackageType == PackageType.NuGet || package.PackageType == PackageType.Chocolatey) && BuildSettings.IsPublishToLocalFeedEnabled;

            // If --nopush was specified, give a detailed message showing what would have been pushed
            if (CommandLineOptions.NoPush)
            {
				StringBuilder destinations = new StringBuilder();
                if (publishToMyGet)
                    destinations.Append(", MyGet");
                if (publishToNuGet)
                    destinations.Append(", NuGet");
                if (publishToChocolatey)
                    destinations.Append(", Chocolatey");
				if (addToLocalFeed)
					destinations.Append(", LocalPackages");

				if (destinations.Length > 0 && destinations[0] == ',')
					destinations.Remove(0, 2);

                _context.Information($"NoPush option skipping publication of {packageName} to {destinations}");
                continue;
            }

            try
            {
                //ApplyReleaseTagToBuild(PackageVersion);

				if (publishToMyGet)
				{
					if (isNuGet)
						PushNuGetPackage(packagePath, BuildSettings.MyGetApiKey, BuildSettings.MyGetPushUrl);
					else
						PushChocolateyPackage(packagePath, BuildSettings.MyGetApiKey, BuildSettings.MyGetPushUrl);

					pushedToMyGet.Add((package.PackageId, package.PackageVersion));
				}

				if (publishToNuGet)
					PushNuGetPackage(packagePath, BuildSettings.NuGetApiKey, BuildSettings.NuGetPushUrl);

				if (publishToChocolatey)
					PushChocolateyPackage(packagePath, BuildSettings.ChocolateyApiKey, BuildSettings.ChocolateyPushUrl);

				if (addToLocalFeed)
					AddPackageToLocalFeed(package);
			}
            catch (Exception ex)
            {
                _context.Error(ex.Message);
                hadErrors = true;
            }
        }

		if (leftForChocolatey.Count > 0)
			_context.Warning($"Not pushed to chocolatey.org: {string.Join(", ", leftForChocolatey)}. " +
				$"After the release, check out tag {BuildSettings.PackageVersion}, build the packages and run the PublishToChocolatey target.");

		// Even after an error, because the packages already pushed still need pinning.
		if (ReleasePolicy.NeedsPinning(BuildSettings.IsPublishToGitHubEnabled, BuildSettings.IsPreRelease) && pushedToMyGet.Count > 0)
			ReportPinLinks(pushedToMyGet);

		if (hadErrors)
			throw new Exception("One of the publishing steps failed.");
	}

	/// <summary>
	/// Gives a maintainer the links that pin the packages on MyGet, in the log and,
	/// in a workflow, in the run's summary.
	/// </summary>
	private static void ReportPinLinks(IEnumerable<(string id, string version)> packages)
	{
		_context.Information("Sign in to MyGet and open each link to pin the package, so MyGet doesn't delete it:");
		foreach (var (id, version) in packages)
			_context.Information($"  {ReleasePolicy.MyGetPinUrl(BuildSettings.MyGetPushUrl, id, version)}");

		var gitHubActions = _context.GitHubActions();
		if (!gitHubActions.IsRunningOnGitHubActions)
			return;

		try
		{
			gitHubActions.Commands.SetStepSummary(ReleasePolicy.PinSummary(BuildSettings.MyGetPushUrl, packages));
		}
		catch (Exception ex)
		{
			// The packages are published and the links are in the log, so don't stop the release.
			_context.Warning("Unable to write the MyGet pin links to the run's summary: " + ex.Message);
		}
	}

    public static void PushNuGetPackage(FilePath packagePath, string apiKey, string url)
    {
        CheckPackageExists(packagePath);
        _context.NuGetPush(packagePath, ReleasePolicy.NuGetPushSettings(apiKey, url));
    }

    public static void PushChocolateyPackage(FilePath packagePath, string apiKey, string url)
    {
        CheckPackageExists(packagePath);
        string fileName = packagePath.GetFilenameWithoutExtension().ToString();
        var (id, version) = ReleasePolicy.SplitPackageFileName(fileName);
        if (PackageVersionExists(ReleasePolicy.PackageQueryUrl(url, id, version)))
        {
            _context.Information($"{id} {version} is already on {url}. Skipping it.");
            return;
        }

        _context.ChocolateyPush(packagePath, new ChocolateyPushSettings() { ApiKey = apiKey, Source = url });
    }

    public static void AddPackageToLocalFeed(PackageDefinition package)
	{
        // Local Feed is always updated, even if the package already exists, so delete it if necessary
        var packageDir = SIO.Path.Combine(BuildSettings.LocalPackagesDirectory, package.PackageId, package.PackageVersion);
        if (SIO.Directory.Exists(packageDir))
            _context.DeleteDirectory(packageDir, new DeleteDirectorySettings() { Recursive = true });

        CheckPackageExists(package.PackageFilePath);
        _context.NuGetAdd(package.PackageFilePath, BuildSettings.LocalPackagesDirectory);
    }

    //public static void ApplyReleaseTagToBuild(string releaseTag)
    //{
    //	_context.Information($"Applying release tag {releaseTag}...");

    //	string currentTag = _context.GitDescribe(BuildSettings.ProjectDirectory, GitDescribeStrategy.Tags);
    //	if (currentTag == releaseTag)
    //	{
    //		_context.Warning("  Tag already set on HEAD, possibly in a prior run.");
    //		return;
    //	}

    //	try
    //	{
    //           _context.GitTag(BuildSettings.ProjectDirectory, releaseTag);
    //           _context.Information($"  Release tagged as {releaseTag}.");

    //		if (releaseTag.Contains("-alpha."))
    //		{
    //			_context.GitPushRef(BuildSettings.ProjectDirectory, BuildSettings.GitHubOwner, BuildSettings.GitHubAccessToken, "origin", releaseTag);
    //			_context.Information($"  Release tag {releaseTag} was pushed to origin.");
    //		}
    //       }
    //       catch (Exception ex)
    //	{
    //		if (!ex.Message.ToLower().Contains("tag already exists"))
    //			throw;

    //		throw new Exception($"The {releaseTag} tag was used on an earlier commit. If no packages have been published, you may be able to remove that tag. Otherwise, you should advance the release version before proceeding.", ex);
    //	}
    //}

    /// <summary>
    /// Re-publish a symbol package after a failure. Must specify --where
    /// if more than one NuGet package exists in the current project.
    /// </summary>
    public static void PublishSymbolsPackage()
	{
		if (!BuildSettings.IsPublishToNuGetEnabled)
			_context.Information("Nothing to publish to NuGet from this run.");
		else if (CommandLineOptions.NoPush)
			_context.Information("NoPush option suppressing publication to NuGet");
		else
		{
			var package = GetSingleNuGetPackage();
			var packageName = $"{package.PackageId}.{package.PackageVersion}.snupkg";
			var packagePath = BuildSettings.PackageDirectory + packageName;
			_context.NuGetPush(packagePath, new NuGetPushSettings() { ApiKey = BuildSettings.NuGetApiKey, Source = BuildSettings.NuGetPushUrl });
		}
	}

	private static PackageDefinition GetSingleNuGetPackage()
	{
        var nugetPackages = BuildSettings.SelectedPackages.Where(p => p.PackageType == PackageType.NuGet);

		switch (nugetPackages.Count())
		{
			case 0:
				throw new Exception("No NuGet packages were selected!");
			case 1:
				return nugetPackages.First();
			default:
				throw new Exception("Multiple NuGet packages found. Select only one using the --where option.");
		}
    }

    private static void CheckPackageExists(FilePath package)
	{
		if (!_context.FileExists(package))
			throw new InvalidOperationException(
				$"Package not found: {package.GetFilename()}.\nCode may have changed since package was last built.");
	}

	public static void CreateDraftRelease()
	{
		string releaseVersion = BuildSettings.PackageVersion;

		if (!BuildSettings.IsPublishToGitHubEnabled)
			_context.Information($"Skipping creation of draft release {releaseVersion} because this is not a production release");
		else if (CommandLineOptions.NoPush)
			_context.Information($"NoPush option skipping creation of draft release for version {releaseVersion}");
		else
		{
			string releaseName = $"{BuildSettings.Title} {releaseVersion}";
			_context.Information($"Creating draft release for {releaseName}");

			try
			{
				var settings = ReleasePolicy.DraftReleaseSettings(BuildSettings.Title, BuildSettings.BuildVersion);
				settings.EnvironmentVariables = ToolEnvironment;
				_context.GitReleaseManagerCreate(BuildSettings.GitHubAccessToken, BuildSettings.GitHubOwner, BuildSettings.GitHubRepository, settings);
			}
			catch
			{
				_context.Error($"Unable to create draft release for {releaseName}.");
				_context.Error($"Check that there is a {releaseVersion} milestone with at least one closed issue.");
				_context.Error("");
				throw;
			}
		}
	}

	private const string UPDATE_RELEASE_ERROR =
		"A direct call to UpdateReleaseNotes is permitted only:\r\n" +
		"  * On the main branch tagged for a production release\r\n" +
		"  * Using option --packageVersion to specify a release version";

	public static void UpdateReleaseNotes()
	{
		string releaseVersion =
			CommandLineOptions.PackageVersion.Exists 
				? CommandLineOptions.PackageVersion.Value
				: BuildSettings.IsPublishToGitHubEnabled 
					? BuildSettings.PackageVersion 
					: null;

		if (releaseVersion == null)
			throw new InvalidOperationException(UPDATE_RELEASE_ERROR);

		if (CommandLineOptions.NoPush)
			_context.Information($"NoPush option skipping update of release notes for version {releaseVersion}");
		else
		{
			string releaseName = $"{BuildSettings.Title} {releaseVersion}";
			_context.Information($"Updating release notes for {releaseName}");

			try
			{
				var settings = ReleasePolicy.DraftReleaseSettings(BuildSettings.Title, new BuildVersion(_context, releaseVersion));
				settings.EnvironmentVariables = ToolEnvironment;
				_context.GitReleaseManagerCreate(BuildSettings.GitHubAccessToken, BuildSettings.GitHubOwner, BuildSettings.GitHubRepository, settings);
			}
			catch
			{
				_context.Error($"Unable to update release notes for {releaseName}.");
				_context.Error($"Check that there is a {releaseVersion} milestone with a matching release.");
				_context.Error("");
				throw;
			}
		}

	}

	public static void DownloadDraftRelease()
	{
		if (!BuildSettings.IsPublishToGitHubEnabled)
			throw new Exception("DownloadDraftRelease requires a production release version!");

		string milestone = BuildSettings.BranchName.Substring(8);

		_context.GitReleaseManagerExport(BuildSettings.GitHubAccessToken, BuildSettings.GitHubOwner, BuildSettings.GitHubRepository, "DraftRelease.md",
			new GitReleaseManagerExportSettings() { TagName = milestone, EnvironmentVariables = ToolEnvironment });
	}

	/// <summary>
	/// Stops a release before anything is pushed, listing every problem found,
	/// rather than letting the publishing tasks skip or fail part way through.
	/// </summary>
	public static void CheckRelease()
	{
		var packageTypes = BuildSettings.SelectedPackages.Select(p => p.PackageType).ToList();
		var problems = new List<string>();

		var facts = new ReleaseFacts
		{
			PackageVersion = BuildSettings.PackageVersion,
			BranchTag = BuildSettings.BranchTag,
			IsPublicRelease = BuildSettings.IsPublishToGitHubEnabled,
			IsMainBuild = BuildSettings.IsMainBranch,
			IsFractionalPreRelease = BuildSettings.IsFractionalPreRelease,
			NeedsNuGetKey = packageTypes.Contains(PackageType.NuGet),
			HasNuGetKey = !string.IsNullOrEmpty(BuildSettings.NuGetApiKey),
			NeedsChocolateyKey = packageTypes.Contains(PackageType.Chocolatey) &&
				ReleasePolicy.PushesToChocolatey(BuildSettings.IsLocalBuild),
			HasChocolateyKey = !string.IsNullOrEmpty(BuildSettings.ChocolateyApiKey),
			HasMyGetKey = !string.IsNullOrEmpty(BuildSettings.MyGetApiKey),
			HasGitHubToken = !string.IsNullOrEmpty(BuildSettings.GitHubAccessToken)
		};

		try { facts.Milestone = FindMilestone(BuildSettings.PackageVersion); }
		catch (Exception ex)
		{
			facts.MilestoneLookupFailed = true;
			problems.Add("Unable to read the milestones from GitHub: " + ex.Message);
		}

		try { facts.IsReleasePublished = IsReleasePublished(BuildSettings.PackageVersion); }
		catch (Exception ex) { problems.Add("Unable to read the releases from GitHub: " + ex.Message); }

		problems.AddRange(ReleasePolicy.FindReleaseProblems(facts));

		if (problems.Count > 0)
		{
			foreach (string problem in problems)
				_context.Error(problem);
			throw new Exception($"Release {BuildSettings.PackageVersion} stopped before publishing anything.");
		}

		_context.Information($"Release {BuildSettings.PackageVersion} passed all checks.");
	}

	private static System.Net.Http.HttpClient CreateGitHubClient()
	{
		var client = new System.Net.Http.HttpClient();
		client.DefaultRequestHeaders.UserAgent.ParseAdd("NUnit.Cake.Recipe");
		client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
		string token = BuildSettings.GitHubAccessToken;
		if (!string.IsNullOrEmpty(token))
			client.DefaultRequestHeaders.Authorization =
				new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
		return client;
	}

	/// <summary>
	/// True if GitHub has a published release for the tag. GitHub's lookup by tag
	/// returns only published releases, so a draft left by a failed run doesn't count.
	/// </summary>
	private static bool IsReleasePublished(string tag)
	{
		using (var client = CreateGitHubClient())
		{
			string url = $"https://api.github.com/repos/{BuildSettings.GitHubOwner}/{BuildSettings.GitHubRepository}" +
				$"/releases/tags/{Uri.EscapeDataString(tag)}";
			var response = client.GetAsync(url).GetAwaiter().GetResult();
			if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
				return false;
			response.EnsureSuccessStatusCode();
			return true;
		}
	}

	/// <summary>
	/// True if the feed answers that it has the package version. Any other answer, or a
	/// failed request, gives false, so the package is pushed as it would have been.
	/// </summary>
	/// <summary>
	/// Stops unless everything the packages depend on is public, listing every problem. This
	/// covers assemblies included from other packages as well as declared dependencies.
	/// </summary>
	public static void CheckDependencies()
	{
		var packed = new List<PackedPackage>();
		foreach (var package in BuildSettings.SelectedPackages)
		{
			CheckPackageExists(package.PackageFilePath);
			using (var stream = SIO.File.OpenRead(package.PackageFilePath))
				packed.Add(ReleaseDependencies.ReadPackage(VersionId(package), stream));
		}

		var restored = _context.GetFiles(BuildSettings.SourceDirectory + "**/obj/project.assets.json")
			.SelectMany(file => ReleaseDependencies.ReadAssetsFile(SIO.File.ReadAllText(file.FullPath)))
			.Distinct()
			.ToList();
		if (restored.Count == 0 && packed.Any(p => p.Assemblies.Count > 0))
			throw new Exception("Unable to check dependencies: no restored packages were found. Build the solution first.");

		var hashes = new Dictionary<string, string>();
		string HashFile(string path)
		{
			if (!hashes.TryGetValue(path, out string hash))
			{
				if (SIO.File.Exists(path))
					using (var stream = SIO.File.OpenRead(path))
						hash = ReleaseDependencies.Hash(stream);
				hashes.Add(path, hash);
			}
			return hash;
		}

		var dependencies = packed.SelectMany(p =>
			ReleaseDependencies.FindDeclared(p).Concat(ReleaseDependencies.FindBundled(p, restored, HashFile))).ToList();

		using (var client = new System.Net.Http.HttpClient())
		{
			client.DefaultRequestHeaders.UserAgent.ParseAdd("NUnit.Cake.Recipe");
			var report = ReleaseDependencies.Check(dependencies, BuildSettings.Packages.Select(VersionId),
				package => AskFeed(client, package), ReleasePolicy.RequiresChocolateyDependencies);

			foreach (string warning in report.Warnings)
				_context.Warning(warning);
			foreach (string problem in report.Problems)
				_context.Error(problem);
			if (report.Problems.Count > 0)
				throw new Exception("Some dependencies aren't public. Use public versions of them before making a public release.");
		}

		_context.Information($"Checked the dependencies of {packed.Count} package(s). None prevents a public release.");

		PackageVersionId VersionId(PackageDefinition package) =>
			new PackageVersionId(package.PackageType, package.PackageId, package.PackageVersion);
	}

	// Tries more than once, so that a brief failure doesn't stop a release
	private static FeedAnswer AskFeed(System.Net.Http.HttpClient client, PackageVersionId package)
	{
		const int ATTEMPTS = 3;
		string url = ReleaseDependencies.FeedUrl(package);
		string reason = "";

		for (int attempt = 1; attempt <= ATTEMPTS; attempt++)
		{
			if (attempt > 1)
				System.Threading.Thread.Sleep(2000);

			try
			{
				using (var response = client.GetAsync(url).GetAwaiter().GetResult())
				{
					int status = (int)response.StatusCode;
					var answer = package.Type == PackageType.Chocolatey
						? ReleaseDependencies.ReadChocolateyAnswer(status)
						: ReleaseDependencies.ReadNuGetAnswer(status, response.Content.ReadAsStringAsync().GetAwaiter().GetResult(), package.Version);
					if (answer != FeedAnswer.Unknown)
						return answer;
					reason = $"status {status}";
				}
			}
			catch (Exception ex) when (ex is System.Net.Http.HttpRequestException || ex is System.Threading.Tasks.TaskCanceledException)
			{
				reason = ex.Message;
			}
		}

		_context.Warning($"No usable answer from {url}: {reason}");
		return FeedAnswer.Unknown;
	}

	private static bool PackageVersionExists(string queryUrl)
	{
		try
		{
			using (var client = new System.Net.Http.HttpClient())
			{
				client.DefaultRequestHeaders.UserAgent.ParseAdd("NUnit.Cake.Recipe");
				var response = client.GetAsync(queryUrl).GetAwaiter().GetResult();
				return response.StatusCode == System.Net.HttpStatusCode.OK;
			}
		}
		catch (Exception ex)
		{
			_context.Warning($"Unable to check {queryUrl}: {ex.Message}");
			return false;
		}
	}

	private static MilestoneInfo FindMilestone(string title)
	{
		using (var client = CreateGitHubClient())
		{
			for (int page = 1; ; page++)
			{
				string url = $"https://api.github.com/repos/{BuildSettings.GitHubOwner}/{BuildSettings.GitHubRepository}" +
					$"/milestones?state=all&per_page=100&page={page}";
				string json = client.GetStringAsync(url).GetAwaiter().GetResult();

				var milestone = ReleasePolicy.ParseMilestone(json, title);
				if (milestone != null || json.Trim() == "[]")
					return milestone;
			}
		}
	}

	/// <summary>Publishes the draft GitHub release created earlier in the run.</summary>
	public static void PublishRelease()
	{
		string tagName = BuildSettings.PackageVersion;

		if (!BuildSettings.IsPublishToGitHubEnabled)
			_context.Information("Skipping PublishRelease because this is not a production release");
		else if (CommandLineOptions.NoPush)
			_context.Information($"NoPush option skipping publication of GitHub release {tagName}");
		else
		{
			_context.Information($"Publishing GitHub release {tagName}");
			_context.GitReleaseManagerPublish(BuildSettings.GitHubAccessToken, BuildSettings.GitHubOwner,
				BuildSettings.GitHubRepository, tagName,
				new GitReleaseManagerPublishSettings() { EnvironmentVariables = ToolEnvironment });
		}
	}

	public static void CreateProductionRelease()
	{
		if (!BuildSettings.IsPublishToGitHubEnabled)
		{
			_context.Information("Skipping CreateProductionRelease because this is not a production release");
		}
		else if (CommandLineOptions.NoPush)
			_context.Information($"NoPush option skipping creation of production release for version {BuildSettings.PackageVersion}");
		else
		{
			string token = BuildSettings.GitHubAccessToken;
			string owner = BuildSettings.GitHubOwner;
			string repository = BuildSettings.GitHubRepository;
			string tagName = BuildSettings.PackageVersion;
            string assets = string.Join<string>(',', BuildSettings.Packages.Select(p => p.PackageFilePath));

			//IsRunningOnWindows()
            //	? $"\"{BuildSettings.NuGetPackage},{BuildSettings.ChocolateyPackage}\""
            //	: $"\"{BuildSettings.NuGetPackage}\"";

			_context.Information($"Publishing release {tagName} to GitHub");
			_context.Information($"  Assets: {assets}");

			_context.GitReleaseManagerAddAssets(token, owner, repository, tagName, assets,
				new GitReleaseManagerAddAssetsSettings() { EnvironmentVariables = ToolEnvironment });
			_context.GitReleaseManagerClose(token, owner, repository, tagName,
				new GitReleaseManagerCloseMilestoneSettings() { EnvironmentVariables = ToolEnvironment });
		}
	}
}
