// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

/// <summary>Issue counts of the milestone named for a release.</summary>
public class MilestoneInfo
{
	public MilestoneInfo(int openIssues, int closedIssues)
	{
		OpenIssues = openIssues;
		ClosedIssues = closedIssues;
	}

	public int OpenIssues { get; }
	public int ClosedIssues { get; }
}

/// <summary>What CheckRelease needs to know about a release run.</summary>
public class ReleaseFacts
{
	public string PackageVersion { get; set; }
	public string BranchTag { get; set; }
	// From the recipe's own publishing policy, IsPublishToGitHubEnabled.
	public bool IsPublicRelease { get; set; }
	// Used only to say why a run isn't a public release.
	public bool IsMainBuild { get; set; }
	public bool IsFractionalPreRelease { get; set; }
	// True if GitHub already has a published (not draft) release for the version.
	public bool IsReleasePublished { get; set; }
	// True if the milestones couldn't be read, so the milestone checks are skipped.
	public bool MilestoneLookupFailed { get; set; }
	public bool NeedsNuGetKey { get; set; }
	public bool HasNuGetKey { get; set; }
	public bool NeedsChocolateyKey { get; set; }
	public bool HasChocolateyKey { get; set; }
	public bool HasMyGetKey { get; set; }
	public bool HasGitHubToken { get; set; }
	public MilestoneInfo Milestone { get; set; }
}

/// <summary>
/// Release decisions the recipe's publishing policy doesn't make itself. Kept free of
/// Git and GitHub calls, except HeadIsOnRemoteBranch, so they can be tested directly.
/// </summary>
public static class ReleasePolicy
{
	/// <summary>Branch name Cake.Git reports for a detached HEAD, as in a run started by a tag.</summary>
	public const string DETACHED_HEAD = "(no branch)";

	/// <summary>Branches whose commits may be released.</summary>
	public static readonly string[] RELEASE_BRANCHES = { "main", "version3" };

	/// <summary>
	/// True on a release branch, or on a detached HEAD whose commit is on one.
	/// Only a detached HEAD is checked by ancestry, so a feature branch never counts.
	/// </summary>
	public static bool IsMainBuild(string branchName, Func<string, bool> headIsOnRemoteBranch)
	{
		if (RELEASE_BRANCHES.Contains(branchName))
			return true;

		return branchName == DETACHED_HEAD && RELEASE_BRANCHES.Any(headIsOnRemoteBranch);
	}

	/// <summary>True if HEAD is reachable from origin/branch. False if that branch wasn't fetched.</summary>
	public static bool HeadIsOnRemoteBranch(ICakeContext context, DirectoryPath repository, string branch)
	{
		int exitCode = context.StartProcess("git", new ProcessSettings
		{
			Arguments = $"merge-base --is-ancestor HEAD refs/remotes/origin/{branch}",
			WorkingDirectory = repository,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		});

		return exitCode == 0;
	}

	/// <summary>
	/// Lists every reason the run may not release. Empty means it may. Covers what the
	/// later tasks would otherwise find part way through: whether the recipe's policy
	/// treats this as a public release, the keys, the milestone the release notes come
	/// from, and a release that is already published.
	/// </summary>
	public static IList<string> FindReleaseProblems(ReleaseFacts facts)
	{
		var problems = new List<string>();
		string version = facts.PackageVersion;

		if (!facts.IsPublicRelease)
			problems.Add(NotPublicReason(facts));

		if (facts.NeedsNuGetKey && !facts.HasNuGetKey)
			problems.Add("NUGET_API_KEY is not set.");
		if (facts.NeedsChocolateyKey && !facts.HasChocolateyKey)
			problems.Add("CHOCO_API_KEY is not set.");
		if (!facts.HasMyGetKey)
			problems.Add("MYGET_API_KEY is not set.");
		if (!facts.HasGitHubToken)
			problems.Add("GITHUB_ACCESS_TOKEN is not set.");

		if (!facts.MilestoneLookupFailed)
		{
			if (facts.Milestone == null)
				problems.Add($"There is no milestone named {version}. The release notes come from it.");
			else
			{
				if (facts.Milestone.OpenIssues > 0)
					problems.Add($"Milestone {version} still has {facts.Milestone.OpenIssues} open issue(s).");
				if (facts.Milestone.ClosedIssues == 0)
					problems.Add($"Milestone {version} has no closed issue, so there are no release notes.");
			}
		}

		if (facts.IsReleasePublished)
			problems.Add($"GitHub release {version} is already published. Release a new version instead.");

		return problems;
	}

	/// <summary>Says which of the recipe's public-release conditions the run fails.</summary>
	public static string NotPublicReason(ReleaseFacts facts)
	{
		string version = facts.PackageVersion;
		string start = $"{version} is not a public release: ";

		if (facts.BranchTag != version)
			return start + $"it isn't tagged on this commit (git describe gives {facts.BranchTag ?? "nothing"}).";
		if (!facts.IsMainBuild)
			return start + "the tagged commit isn't on main on GitHub. Push main before the tag, then " +
				"delete the tag on GitHub and push it again.";
		if (facts.IsFractionalPreRelease)
			return start + "it is a fractional version, which is published only to MyGet.";

		int dash = version.IndexOf('-');
		if (dash < 0)
			return start + "it doesn't meet the recipe's release conditions.";
		string label = version.Substring(dash + 1).Split('.')[0];
		return start + $"label {label} isn't one we release. Use a stable, beta or rc version.";
	}

	/// <summary>
	/// Settings for creating (or updating) the GitHub release for a version, from the milestone
	/// named for it. A pre-release version gives a release marked as a pre-release.
	/// </summary>
	public static GitReleaseManagerCreateSettings DraftReleaseSettings(string title, BuildVersion version)
	{
		return new GitReleaseManagerCreateSettings()
		{
			Name = $"{title} {version.PackageVersion}",
			Milestone = version.PackageVersion,
			Prerelease = version.IsPreRelease
		};
	}

	/// <summary>
	/// Settings for pushing a NuGet package. A version the feed already has is skipped, so
	/// a release can be run again after a partial failure, and CI and Release can both
	/// push the same version to MyGet.
	/// </summary>
	public static NuGetPushSettings NuGetPushSettings(string apiKey, string source) =>
		new NuGetPushSettings() { ApiKey = apiKey, Source = source, SkipDuplicate = true };

	/// <summary>
	/// The feed URL that answers whether a package version exists, for a Chocolatey push URL.
	/// choco push has no option to skip a version the feed already has.
	/// </summary>
	public static string PackageQueryUrl(string pushUrl, string id, string version)
	{
		string queryBase = new Uri(pushUrl).Host == "push.chocolatey.org"
			? "https://community.chocolatey.org/api/v2/"
			: pushUrl.TrimEnd('/') + "/";

		return queryBase + $"Packages(Id='{id}',Version='{version}')";
	}

	/// <summary>
	/// True if packages pushed to MyGet must be pinned there. MyGet deletes older
	/// pre-release versions that aren't pinned, but keeps stable ones. Development
	/// builds are left to its normal retention.
	/// </summary>
	public static bool NeedsPinning(bool isPublicRelease, bool isPreRelease) => isPublicRelease && isPreRelease;

	/// <summary>
	/// The page that pins a package version on MyGet, for a feed's push URL. It works only
	/// for a signed-in maintainer: MyGet has no way to pin a version with an API key.
	/// </summary>
	public static string MyGetPinUrl(string pushUrl, string id, string version)
	{
		var uri = new Uri(pushUrl);
		// The path is /F/<feed>/api/v2
		string feed = uri.Segments[2].TrimEnd('/');
		string escapedId = Uri.EscapeDataString(id);

		return $"{uri.GetLeftPart(UriPartial.Authority)}/Package/PinPackage/{feed}" +
			$"?packageType=nuget&packageId={escapedId}&packageVersion={Uri.EscapeDataString(version)}&packageTitle={escapedId}";
	}

	/// <summary>Markdown for a release run's summary, with a link to pin each package.</summary>
	public static string PinSummary(string pushUrl, IEnumerable<(string id, string version)> packages)
	{
		var lines = new List<string>
		{
			"### Pin the packages on MyGet",
			"",
			"MyGet deletes older pre-release versions that aren't pinned. Sign in to MyGet, then open each link.",
			""
		};
		lines.AddRange(packages.Select(p => $"- [{p.id} {p.version}]({MyGetPinUrl(pushUrl, p.id, p.version)})"));

		return string.Join("\n", lines) + "\n";
	}

	// TEMPORARY: set to true, or remove with PushesToChocolatey, once the key the release
	// workflows use can push all our packages to chocolatey.org. Until then it gets a 403.
	private static readonly bool WORKFLOWS_PUSH_TO_CHOCOLATEY = false;

	/// <summary>
	/// True if Publish pushes packages to chocolatey.org. A release run by a workflow doesn't
	/// for now: the packages are pushed afterwards, by a local run of PublishToChocolatey.
	/// </summary>
	public static bool PushesToChocolatey(bool isLocalBuild) => isLocalBuild || WORKFLOWS_PUSH_TO_CHOCOLATEY;

	/// <summary>
	/// True if a release must stop when a Chocolatey dependency isn't on chocolatey.org. For
	/// now they only give warnings, because they may still be waiting to be pushed by hand.
	/// </summary>
	public static bool RequiresChocolateyDependencies => WORKFLOWS_PUSH_TO_CHOCOLATEY;

	/// <summary>Splits a package file name such as my-package.1.2.0-beta001 into id and version.</summary>
	public static (string id, string version) SplitPackageFileName(string fileName)
	{
		var match = System.Text.RegularExpressions.Regex.Match(fileName, @"^(.+?)\.(\d+\.\d+\.\d+.*)$");
		if (!match.Success)
			throw new InvalidOperationException($"Can't find the version in package file name {fileName}.");
		return (match.Groups[1].Value, match.Groups[2].Value);
	}

	/// <summary>Finds a milestone by exact title in GitHub's milestones JSON. Null if absent.</summary>
	public static MilestoneInfo ParseMilestone(string milestonesJson, string title)
	{
		using (var document = System.Text.Json.JsonDocument.Parse(milestonesJson))
		{
			foreach (var milestone in document.RootElement.EnumerateArray())
				if (milestone.GetProperty("title").GetString() == title)
					return new MilestoneInfo(
						milestone.GetProperty("open_issues").GetInt32(),
						milestone.GetProperty("closed_issues").GetInt32());
		}

		return null;
	}
}
