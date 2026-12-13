# Reviewing Trimbox dependencies

A package suggestion, including one from an AI, is not evidence that the package
is genuine. Before installing anything, check the exact ID against the original
maintainer's documentation and the NuGet listing. Confirm the publisher, source
repository and release. Check advisories. If any of these disagree, stop. Never
try spelling variants by installing them.

## What is enforced

Normal .NET restore and build use a per-project list of reviewed direct package
IDs and versions in `Directory.Build.targets`. The engine and its tests do not
need external packages. `NuGet.Config` and `Directory.Build.props` restrict
normal restores to nuget.org. The checked-in package locks also pin transitive
packages and content hashes. The installer checks the vpk tool version before
installation and uses the same feed configuration.

## Intentional change

1. Review the origin first, including new transitive dependencies. Do not run
   `dotnet add package` or accept automated suggestions as a discovery tool.
2. Edit the project and the reviewed list together. For a Velopack bump also
   review the matching vpk tool pin in `BuildInstaller.ps1`.
3. Only for a reviewed change, regenerate affected locks in a clean checkout
   with `dotnet restore <project> -p:RestoreLockedMode=false --force-evaluate`.
   Inspect the full diff. Do not accept unexpected new dependencies or changed
   hashes for the same release.
4. Repeat a normal locked restore and Release build. Run the affected tests.
   Include the lockfiles and rationale in the same review.

These checks reduce accidental installs. They cannot prove a package is safe,
protect against edits to the policy itself or guarantee the integrity of an
already-populated cache. Use a trusted clean cache for releases. Bundled native
tools, arbitrary scripts, SDK selection and standalone CLI installs are outside
the project package gate.
