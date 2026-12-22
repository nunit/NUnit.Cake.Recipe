// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

/// <summary>What a public feed says about a package version.</summary>
public enum FeedAnswer
{
	Public,
	NotPublic,
	// The feed couldn't be reached, or gave an answer we don't understand
	Unknown
}

/// <summary>A package version on a particular type of feed.</summary>
public record PackageVersionId(PackageType Type, string Id, string Version);

/// <summary>An assembly in a restored NuGet package.</summary>
public record RestoredAssembly(PackageVersionId Package, string FilePath)
{
	public string FileName => SIO.Path.GetFileName(FilePath);
}

/// <summary>An assembly in a package we built, with a hash of its content.</summary>
public record PackedAssembly(string FileName, string Hash);

/// <summary>The parts of a package we built that say what it depends on.</summary>
public record PackedPackage(PackageVersionId Package, string Nuspec, IList<PackedAssembly> Assemblies);

/// <summary>
/// Something a package we built needs. It is satisfied if any of the sources is public. A
/// bundled assembly that can't be traced to a restored package has no sources.
/// </summary>
public record ReleaseDependency(string UsedBy, string BundledAssembly, IList<PackageVersionId> Sources);

/// <summary>Problems stop a release. Warnings don't.</summary>
public record DependencyReport(IList<string> Problems, IList<string> Warnings);

/// <summary>
/// Finds what the packages in a release depend on, and whether it's all public. Kept free of
/// file system and network calls, so the decisions can be tested directly.
/// </summary>
public static class ReleaseDependencies
{
	private static readonly string[] ASSEMBLY_EXTENSIONS = { ".dll", ".exe" };

	/// <summary>Reads the nuspec and hashes the assemblies of a .nupkg file.</summary>
	public static PackedPackage ReadPackage(PackageVersionId package, SIO.Stream stream)
	{
		using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true))
		{
			var nuspec = zip.Entries.FirstOrDefault(e => e.FullName == e.Name && e.Name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))
				?? throw new InvalidOperationException($"{package.Id} {package.Version} has no nuspec.");

			var assemblies = new List<PackedAssembly>();
			foreach (var entry in zip.Entries.Where(e => IsAssembly(e.Name)))
				using (var content = entry.Open())
					assemblies.Add(new PackedAssembly(entry.Name, Hash(content)));

			using (var reader = new SIO.StreamReader(nuspec.Open()))
				return new PackedPackage(package, reader.ReadToEnd(), assemblies);
		}
	}

	public static string Hash(SIO.Stream stream) =>
		Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));

	/// <summary>Lists the assemblies of the NuGet packages restored for a project, from its project.assets.json.</summary>
	public static IList<RestoredAssembly> ReadAssetsFile(string json)
	{
		var restored = new List<RestoredAssembly>();

		using (var document = System.Text.Json.JsonDocument.Parse(json))
		{
			var folders = document.RootElement.GetProperty("packageFolders").EnumerateObject().Select(f => f.Name).ToList();

			foreach (var library in document.RootElement.GetProperty("libraries").EnumerateObject())
			{
				if (library.Value.GetProperty("type").GetString() != "package")
					continue;

				string[] idAndVersion = library.Name.Split('/');
				var package = new PackageVersionId(PackageType.NuGet, idAndVersion[0], idAndVersion[1]);
				string path = library.Value.GetProperty("path").GetString();

				foreach (var file in library.Value.GetProperty("files").EnumerateArray().Select(f => f.GetString()).Where(IsAssembly))
					foreach (string folder in folders)
						restored.Add(new RestoredAssembly(package, $"{folder.TrimEnd('/', '\\')}/{path}/{file}"));
			}
		}

		return restored;
	}

	/// <summary>Finds the dependencies declared in a package's nuspec, on the same type of feed.</summary>
	public static IList<ReleaseDependency> FindDeclared(PackedPackage package)
	{
		return System.Xml.Linq.XDocument.Parse(package.Nuspec).Descendants()
			.Where(e => e.Name.LocalName == "dependency")
			.Select(e => (id: (string)e.Attribute("id"), version: LowestVersion((string)e.Attribute("version"))))
			.Where(d => d.version != "")
			.Select(d => new ReleaseDependency(UsedBy(package), null,
				new[] { new PackageVersionId(package.Package.Type, d.id,
					package.Package.Type == PackageType.Chocolatey ? ChocolateyVersion(d.version) : d.version) }))
			.ToList();
	}

	/// <summary>
	/// Traces the assemblies in a package to the restored NuGet packages they came from, by
	/// content. An assembly whose name isn't in any restored package is our own.
	/// </summary>
	public static IList<ReleaseDependency> FindBundled(PackedPackage package,
		IEnumerable<RestoredAssembly> restored, Func<string, string> hashFile)
	{
		var restoredByName = restored.ToLookup(r => r.FileName, StringComparer.OrdinalIgnoreCase);

		return package.Assemblies
			.Where(a => restoredByName.Contains(a.FileName))
			.Select(a => new ReleaseDependency(UsedBy(package), a.FileName, restoredByName[a.FileName]
				.Where(r => hashFile(r.FilePath) == a.Hash)
				.Select(r => r.Package)
				.Distinct()
				.ToList()))
			.ToList();
	}

	/// <summary>The feed URL that lists the versions of a NuGet package, or answers for one Chocolatey version.</summary>
	public static string FeedUrl(PackageVersionId package) => package.Type == PackageType.Chocolatey
		? ReleasePolicy.PackageQueryUrl(BuildSettings.ChocolateyPushUrl, package.Id, package.Version)
		: $"https://api.nuget.org/v3-flatcontainer/{package.Id.ToLowerInvariant()}/index.json";

	public static FeedAnswer ReadNuGetAnswer(int statusCode, string body, string version)
	{
		if (statusCode != 200)
			return statusCode == 404 ? FeedAnswer.NotPublic : FeedAnswer.Unknown;

		try
		{
			using (var document = System.Text.Json.JsonDocument.Parse(body))
				return document.RootElement.GetProperty("versions").EnumerateArray()
					.Any(v => Normalize(v.GetString()) == Normalize(version))
						? FeedAnswer.Public
						: FeedAnswer.NotPublic;
		}
		catch (Exception ex) when (ex is System.Text.Json.JsonException || ex is InvalidOperationException || ex is KeyNotFoundException)
		{
			return FeedAnswer.Unknown;
		}
	}

	public static FeedAnswer ReadChocolateyAnswer(int statusCode) =>
		statusCode == 200 ? FeedAnswer.Public : statusCode == 404 ? FeedAnswer.NotPublic : FeedAnswer.Unknown;

	/// <summary>
	/// Reports each dependency that isn't public, or can't be checked. Dependencies released
	/// together with the packages that need them are fine. Unless chocolateyIsRequired is
	/// true, Chocolatey dependencies give warnings rather than problems.
	/// </summary>
	public static DependencyReport Check(IEnumerable<ReleaseDependency> dependencies,
		IEnumerable<PackageVersionId> released, Func<PackageVersionId, FeedAnswer> askFeed, bool chocolateyIsRequired)
	{
		var report = new DependencyReport(new List<string>(), new List<string>());
		var answers = released.ToDictionary(Key, _ => FeedAnswer.Public);

		FeedAnswer Ask(PackageVersionId package)
		{
			if (!answers.TryGetValue(Key(package), out FeedAnswer answer))
				answers.Add(Key(package), answer = askFeed(package));
			return answer;
		}

		// Untraced assemblies are grouped by name, the rest by where they come from
		foreach (var group in dependencies.GroupBy(d => d.Sources.Count == 0
			? d.BundledAssembly.ToLowerInvariant()
			: string.Join(";", d.Sources.Select(Key).OrderBy(k => k, StringComparer.Ordinal))))
		{
			var sources = group.First().Sources;

			if (sources.Count == 0)
			{
				report.Problems.Add($"Unable to tell which package {group.First().BundledAssembly} came from. It has the name of a file " +
					$"in a restored package, but not the same content. Try a clean build. Used by {string.Join(", ", group.Select(d => d.UsedBy).Distinct())}.");
				continue;
			}

			if (sources.Any(s => Ask(s) == FeedAnswer.Public))
				continue;

			bool isChocolatey = sources[0].Type == PackageType.Chocolatey;
			string feed = isChocolatey ? "chocolatey.org" : "nuget.org";
			string names = string.Join(" or ", sources.Select(s => $"{s.Id} {s.Version}"));
			string message = sources.Any(s => Ask(s) == FeedAnswer.Unknown)
				? $"Unable to check whether {names} is on {feed}."
				: $"{names} is not on {feed}.";

			(isChocolatey && !chocolateyIsRequired ? report.Warnings : report.Problems)
				.Add($"{message} Used by {Users(group)}.");
		}

		return report;
	}

	private static string UsedBy(PackedPackage package) => $"{package.Package.Id} {package.Package.Version}";

	// Names each package once, with any assemblies it includes
	private static string Users(IEnumerable<ReleaseDependency> dependencies) =>
		string.Join(", ", dependencies.GroupBy(d => d.UsedBy).Select(user =>
		{
			var assemblies = user.Where(d => d.BundledAssembly != null).Select(d => d.BundledAssembly)
				.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
			return assemblies.Count == 0 ? user.Key : $"{user.Key} (includes {string.Join(", ", assemblies)})";
		}));

	// The form our Chocolatey packages are published in. BuildSettings.ChocolateyPackageVersion
	// uses the same rule for the version being built.
	private static string ChocolateyVersion(string version)
	{
		var match = System.Text.RegularExpressions.Regex.Match(version, @"^([\d.]+-[A-Za-z]+)\.(\d+)(?:\.(\d+))?$");
		if (!match.Success)
			return version;

		string result = $"{match.Groups[1].Value}{int.Parse(match.Groups[2].Value):000}";
		return match.Groups[3].Success ? $"{result}-{int.Parse(match.Groups[3].Value):000}" : result;
	}

	private static bool IsAssembly(string fileName) =>
		ASSEMBLY_EXTENSIONS.Any(ext => fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

	// The lowest version a dependency's version range allows, or empty if it has no lower limit
	private static string LowestVersion(string range) => (range ?? "").Split(',')[0].Trim('[', ']', '(', ')', ' ');

	private static string Key(PackageVersionId package) =>
		$"{package.Type}|{package.Id.ToLowerInvariant()}|{Normalize(package.Version)}";

	// As NuGet compares versions: no build metadata, at least three numbers, no fourth zero, any case
	private static string Normalize(string version)
	{
		version = version.Split('+')[0].ToLowerInvariant();
		int dash = version.IndexOf('-');
		string label = dash < 0 ? "" : version.Substring(dash);
		var numbers = (dash < 0 ? version : version.Substring(0, dash)).Split('.').ToList();

		while (numbers.Count < 3)
			numbers.Add("0");
		if (numbers.Count == 4 && numbers[3] == "0")
			numbers.RemoveAt(3);

		return string.Join(".", numbers) + label;
	}
}
