# GitHub Actions workflow templates

Standard workflows for the repositories that build with NUnit.Cake.Recipe: the engine, the
console runner and the packages they depend on. Each repository has two workflows:

| Template | Save as | What it does |
|---|---|---|
| [CI_Template.yml](CI_Template.yml) | `.github/workflows/CI.yml` | Builds, tests and packages every push to `main` and every pull request, and publishes builds of `main` to MyGet. |
| [Release_Template.yml](Release_Template.yml) | `.github/workflows/Release.yml` | When a version tag is pushed, checks that the release is ready, then publishes it to MyGet, nuget.org, Chocolatey and GitHub and closes its milestone. |

## Using a template

1. Check that the repository meets the requirements below, in particular the recipe version
   in `build.cake`'s `#load` line.
2. Copy the template into the repository under the name given above.
3. Replace each `<TOKEN>` with the value for the repository.
4. Work through the `##` notes, including the header and the indented ones. Each marks a line
   that may differ between repositories and says what to change. Delete the `##` notes when
   you're done, and keep the `#` comments.
5. Leave everything else as it is. Lines without a `##` note are meant to be the same in every
   repository. To change one of them, change the template first, then each repository.
6. If the repository already had workflows for these jobs, take their SDK lists, extra
   targets and upload paths into the new files, then delete the old files. Update the
   solution's Solution Items to match.

## What the repository needs

- **NUnit.Cake.Recipe 2.0.0-beta.6 or later.** The `Release` and `CheckRelease` targets first
  appeared in that version.
- **`.config/dotnet-tools.json`** with `cake.tool`. The release workflow also needs
  `gitreleasemanager.tool`.
- **`GitReleaseManager.yaml`**, for the release notes.
- **The organization secrets** `PUBLISH_MYGET_ORG`, `PUBLISH_NUGET_ORG`,
  `PUBLISH_CHOCOLATEY_ORG` and `GH_ACCESS_CP`. On nuget.org and Chocolatey, the accounts behind
  those keys must be owners of the repository's packages, or the push is refused.

## Making a release

Create a milestone named for the version (for example `4.0.0-beta.7`), close or move its
issues, then tag the release commit on `main` and push that tag alone:

```
git tag 4.0.0-beta.7
git push origin 4.0.0-beta.7
```

The recipe's `CheckRelease` task stops the run before anything is published unless the tagged
commit is on `main`, the version is stable or a non-fractional beta or rc, the keys are
present and the milestone has no open issues. A `dev` or `alpha` tag therefore publishes
nothing.
