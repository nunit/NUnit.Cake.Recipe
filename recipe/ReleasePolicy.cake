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
	/// Lists every reason the run may not release. Empty means it may. Only covers
	/// what the publishing tasks would otherwise find part way through: whether the
	/// recipe's policy treats this as a public release, the keys, and open issues.
	/// A missing milestone is left to CreateDraftRelease, which runs before Publish.
	/// </summary>
	public static IList<string> FindReleaseProblems(ReleaseFacts facts)
	{
		var problems = new List<string>();
		string version = facts.PackageVersion;

		if (!facts.IsPublicRelease)
			problems.Add($"{version} is not a public release: it must be a stable, beta or rc version, " +
				$"not fractional, tagged on a commit on main (git describe gives {facts.BranchTag ?? "nothing"}).");

		if (facts.NeedsNuGetKey && !facts.HasNuGetKey)
			problems.Add("NUGET_API_KEY is not set.");
		if (facts.NeedsChocolateyKey && !facts.HasChocolateyKey)
			problems.Add("CHOCO_API_KEY is not set.");
		if (!facts.HasMyGetKey)
			problems.Add("MYGET_API_KEY is not set.");
		if (!facts.HasGitHubToken)
			problems.Add("GITHUB_ACCESS_TOKEN is not set.");

		if (facts.Milestone != null && facts.Milestone.OpenIssues > 0)
			problems.Add($"Milestone {version} still has {facts.Milestone.OpenIssues} open issue(s).");

		return problems;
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
