# Realism Common Lib Prepatch

BepInEx preloader patcher. Before the game loads `Assembly-CSharp.dll`, it adds the members Realism needs: new item stat fields, inspect-panel attribute ids, new enum values.

The definitions come from the shared schema (`spt-realism-common-lib-schema`), so the client and server always agree. It references only Mono.Cecil and BepInEx, not the game assemblies, which must not load before they're patched.

## Building

**Requirements:** the [.NET 10 SDK](https://dotnet.microsoft.com/download) and an SPT 4.1.x install.

### Get the dependencies

Clone these repos into the same parent folder as this one, keeping their folder names:

- [spt-realism-common-lib-schema](https://github.com/space-commits/spt-realism-common-lib-schema)

```
<any folder>\
  SptPath.user.props
  spt-realism-common-lib-prepatch\
  spt-realism-common-lib-schema\
```

### Set `SptDir`

`SptDir` is the SPT install folder. The build reads the game, BepInEx and SPT assemblies from it.

The easiest way is a `SptPath.user.props` file in the parent folder, next to the repos. It applies to every repo in that folder:

```xml
<Project>
  <PropertyGroup>
    <SptDir>C:\Games\SPT</SptDir>
  </PropertyGroup>
</Project>
```

Other ways, which take priority over the file:
- an `SptDir` environment variable;
- on the command line: `dotnet build -p:SptDir="C:\Games\SPT"`.

You can also put `SptPath.user.props` in this repo's folder (it's gitignored). If your SPT server isn't in `SptDir\SPT_Runtime`, also set `SptServerDir` to the folder with `SPT.Server.exe`.

### Copy builds into your SPT install (optional)

By default a build only writes to this repo's `bin` folder. To have it copied into your SPT install too, add `<DeployToSpt>true</DeployToSpt>` to `SptPath.user.props`, or pass `-p:DeployToSpt=true`. Close the game and the SPT server first, or the copy fails on locked files.

### Build

```powershell
dotnet build -c Release
```

With `DeployToSpt`, the build copies `spt-realism-common-lib-prepatch.dll` into `BepInEx\patchers` in your SPT install.

## Patched compile reference

The client mods (`spt-realism-common-lib`, `spt-stance-overhaul`, `spt-plates-overhaul`, `SPT-FOV-Fix`) read the added members directly, so they compile against a copy of `Assembly-CSharp.dll` with this patcher already applied. Building `spt-realism-common-lib` generates it automatically (`build\PatchedReference.targets`), the first time and whenever this patcher, the game's `Assembly-CSharp.dll` or the tool changes. To regenerate it by hand:

```powershell
.\tools\Update-PatchedReference.ps1
```

The script builds this patcher, then runs `tools\PatchedReferenceBuilder` on the game's `Assembly-CSharp.dll`. The tool does what the BepInEx preloader does, offline. It writes:
- `References\Assembly-CSharp.dll`, the patched copy;
- `References\Assembly-CSharp.manifest.txt`, a list of every added member.

Both are gitignored. The copy is compile-time only. In game, the installed patcher patches the real assembly in memory.

Options: `-SptDir <SPT install>` (default: the `SptDir` the builds use), `-Configuration Debug|Release` (default Release).
