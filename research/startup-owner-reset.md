# 1.8.5 startup transpiler owner reset

## Exact inputs and method layout

Inspected the actual ZIP members in the supplied `5yy7f/modpack.zip`, not a
fresh upstream build:

| Assembly | SHA-256 |
| --- | --- |
| `mods/roughseas_5.0.1.zip` → `RoughSeas.dll` | `d0fac1965cb3c991f563a1272e70c80054397ca1f868e31c35f97c4a4d0a3a65` |
| `mods/overhaulliblegacycompat_1.2.17.zip` → `OverhaullibLegacyCompat.dll` | `be0a5e6dd7e89e01bbc9370dbf24f06150c18c2c6837f5316387019ff5a70ff2` |

`RoughSeas.Propulsion.MountStrokes` still owns `DrawnShare`, `Pace`, and
`Finish`. Each exact DLL body contains **one** `callvirt` to
`Vintagestory.API.Common.IAnimationManager.GetAnimationState(string)`, returning
`RunningAnimation`. There is no missing read in the unpatched bundled method
and no reason to guess a concrete legacy/CO manager owner. The legacy DLL's
`CombatOverhaul.Integration.AnimationPatches` handles animation API calls; a
full IL search found no `MountStrokes` or Rough Seas reference there. It was
loaded in the regression process as the exact supplied dependency, not started
as a complete game mod (its unrelated patches are not claimed covered).

The current `mY6aN/client-main.log` at lines 103–116 reports failure from
`RewriteStrokeReads` while installing the rowing hooks. It does not record
Harmony's complete patch registry or prove which prior startup populated it.

## Reproduction and bounded fix

The original supplied Quiet Rough Seas 1.8.4 source installs successfully once
against those DLLs. Repeating its startup installer in the same process, with
its persistent `quietroughseas` Harmony owner still registered, reproduces the
exact logged exception: `Expected exactly one MountStrokes animation state
read; found 0`. Harmony chains the duplicate transpilers: the first replaces
the one raw read, and the second sees no raw read. The instance/static guard
inside one source assembly does not provide ownership across newly compiled
source-mod assemblies. The code has no cleanup for the old owner's registry.
This is a demonstrated failure mechanism, not proof that the supplied log's
unrecorded preceding lifecycle was a reload.

The change in `LoadHarmony` removes **only owner `quietroughseas`** before
reinstalling its hooks, and emits a notification when replacing previous
hooks. It does not loosen the count assertion, catch-and-ignore the transpiler
failure, rewrite legacy/engine methods, or remove other owners' patches.
The original strict 0-read and 2-read errors still throw.

Production source/config are based on the exact pack's 1.8.4, not the older
1.8.1 collection gitlink. All eight production source files are retained; only
`src/QuietRoughSeas.cs` changes relative to the exact 1.8.4 source baseline.
Existing rowing, quiet logs, hull hit gating, power/current/lightning policy,
client renderer/animation guards and player-motion protections are retained.
No separate compatibility mod or duplicate ID is introduced; version is
1.8.5 and ID remains `quietroughseas`.

## Actual RED/GREEN

`startup-red.txt`: original supplied 1.8.4 source, exit 1, exact `found 0` error
at repeated startup after successful initial rowing/cosmetic installs.

`startup-green.txt`: repaired source, exit 0, **33 runtime assertions** with
real Harmony and the exact Rough Seas DLL, including:

- Exact original IL owner/read count for all three targets.
- Full original cosmetic animation and renderer hook installation/reinstallation.
- Ordinary third-party repatch/unpatch wrapper rebuilds.
- Repeated startup leaves exactly one owned transpiler on each rowing target.
- A foreign owner's postfix remains present.
- 0-read and 2-read unexpected IL still fails loudly.
- Manager/animator readiness, native player manager FP/TP lookup, progress,
  speed scaling, upstream Finish bookkeeping, recovery and unrelated exceptions.

The runner compiles all eight real production source files against supplied
Vintage Story 1.22.7 assemblies using .NET SDK 10. External binaries are never
included in the mod ZIP. Reproduce (run from this directory; provide your paths):

```sh
python tests/run-startup.py \
  --game "$GAME_PATH" \
  --rough-seas "$ROUGH_SEAS_DLL" \
  --legacy-compat "$LEGACY_COMPAT_DLL" \
  --dotnet "$DOTNET_ROOT/dotnet" \
  --output "$TMPDIR/qrs-green"
```

For the RED run add `--source /path/to/extracted/quietroughseas_1.8.4/src`
and use a distinct output directory. Commands and full outputs from this run
are preserved in the adjacent evidence files.

```sh
python -m unittest discover -s tests -p test_package.py -v
python package.py
```

Packaging checks assert byte-identical repeated ZIPs, fixed ZIP timestamps and
permissions, sorted entry order, CRC/content equality, the unchanged config,
correct metadata, no DLL/test/config payload in the install ZIP, and rejection
of symlink output paths. Config is delivered separately, as before.

## Limits and collection integration

No game/world mutation, commits, pushes, PRs or collection index edits were
performed. No full client, live Harmony registry from the user's session,
server/world startup or rendered multiplayer acceptance was exercised. The
standalone C# harness directly exercises startup-install boundaries, not the
complete game modloader. Check the next actual client startup for all expected
hook notifications and no `Could not patch Rough Seas` warning.

The parent integrator must replace the gitlink with tracked files if using the
single collection PR route, and remove only this submodule's `.gitmodules`
section. This directory has no nested `.git` metadata. The previous gitlink
points at 1.8.1, so baseline import changes must be reviewed separately from
the focused 1.8.4→1.8.5 fix. See `NOTICE.md`: upstream attribution is preserved,
but neither supplied source had a license grant, so licensing remains an
explicit permission/ownership question rather than a fabricated license.
