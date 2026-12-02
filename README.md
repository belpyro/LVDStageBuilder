# LVD Stage Builder

A standalone mod for KSP 1.12.5: manually assemble logical stages and obtain
masses and engine parameters for KSPTOT Launch Vehicle Designer. Works in the
VAB and SPH. RealFuels is supported without a mandatory reference to its DLL.

## Usage

1. Restart KSP after installation. Open a craft in the VAB.
2. Open **LVD Stage Builder** with the **LVD** button on the application launcher.
3. Enter a name and click **Create stage**. A permanent stage number is assigned.
4. Open the desired part's right-click menu. Set **Stage selection** to that
   number using the numeric control, similar to fuel priority. Steps of 1 and
   10 are available. Zero means unassigned.
5. The assigned stage name appears next to the control. Membership and counters
   in the main window update immediately.
6. Select a stage in the window and click **Calculate**.

New stages are empty. The mod does not use KSP's staging column to assign parts
and does not automatically add child parts.

With **Include symmetry counterparts** enabled, the number is assigned to the
selected part and its actual symmetry counterparts. When disabled, only the
selected part changes. Toggling the setting does not alter existing assignments.
Each part instance is counted once and its parameters are read separately.

For four R7 boosters, separately assign a tank, engine and fin to one stage:
with symmetry enabled, this gives 12 parts. Add other components manually.

Drag the title bar to move the window. Drag the bottom-right corner to resize;
Esc cancels the current resize operation. The size is retained when closing and
reopening the window in the current editor and is constrained to the screen.
The left stage panel and right calculation panel scroll independently. Copy and
export buttons are at the bottom of the right panel.

Numbers are unique within a craft. Renaming does not change them, and deleted
numbers are not reused. Deleting a stage assigns its parts to 0. The control
initially ranges from 0 to 100 and expands as stages are created. A nonexistent
number is rejected while preserving the previous assignment.

The catalog, next number, symmetry setting and resource rules are saved in the
craft file. Metadata is duplicated in all part modules, so changing the root
part does not remove the catalog. Adding a subassembly with a different catalog
does not automatically import its stage numbers into the current craft.

## Standard saving and loading

After assigning stages, save the craft using the normal KSP button in the VAB
or SPH (or Ctrl+S). No separate mod settings file is required. Loading that craft
through the standard KSP dialog automatically restores:

- Stage names and permanent numbers.
- Each part's assignment.
- The next free number, including gaps left by deletion.
- The symmetry setting.
- Resource accounting rules.

The same data is stored in part modules in standard .sfs game saves. When an
editor Undo/Redo snapshot is restored, the mod rereads its saved catalog instead
of replacing it with the newer current version.

Save changes with the stock craft save button. Recalculate masses and engine
parameters with **Calculate** so that loading or modifying a design does not
leave stale results on screen.

## Performance

Part counters and grouping are cached and refreshed after membership changes.
Rendering uses prepared strings and dictionary lookups by stage number. Engine
groups are computed once per calculation.

Repeated craft-change events are coalesced. Ordinary resource and dimension
changes do not trigger another module search if the set of parts is unchanged.
A fallback membership check runs once per second without LINQ lists or new
identifier sets. Masses and performance are read when **Calculate** is pressed,
not every frame.

## Reading the calculation

- **Structural dry mass**: only the selected parts, including current module
  adjustments; upper stages are not added.
- **Retained resource mass**: resources not consumed by the main engines in
  this model, such as an RCS reserve.
- **LVD Dry Mass**: structural mass plus retained resources.
- **LVD tank initial mass**: currently loaded consumable propellants. Maximum
  capacity is shown separately to distinguish fill level from tank volume.
- **Assigned block wet mass**: the sum of the preceding mass components, without
  counting the payload twice.

The rule beside each resource cycles through **automatic → LVD propellant →
retained in dry mass**. Automatic mode uses the propellants of engines assigned
to the stage. Choose rules deliberately for external feeds and separately
modeled RCS. Retained reserves are treated as constant mass; their in-flight
consumption is not modeled by this approximation.

Thrust and total mass flow are summed for identical engines. Isp is not summed.
Different performance, modes and mixtures remain separate groups. Both nominal
Isp and **LVD Isp** are shown; the latter is consistent with total mass flow,
including HTP flow marked ignoreForIsp. Pressure tables use kPa, thrust uses kN,
mass uses tonnes, flow uses kg/s and Isp uses seconds. The thrust limiter is
already included and must not be applied again in LVD.

Reports use the current RealFuels configuration, actual resource fill and current
procedural-part masses. Part.mass already contains module adjustments; the mod
does not add them twice. UI masses have six decimal places in tonnes, while
exports preserve the source number's precision. Decimal places do not indicate
the physical accuracy of the model.

**Copy LVD report** copies the selected stage's report to the clipboard.
**Export all stages TXT / CSV / JSON** calculates every created stage from one
fresh part snapshot and writes three combined craft files to:

    GameData/LVDStageBuilder/PluginData/Exports/

Filename pattern: `%vessel_name%_lvd_%timestamp%`. The UTC timestamp includes
milliseconds. For example, a multistage craft produces:

    R7-Base Luna-1_lvd_20261130T120000000Z.txt
    R7-Base Luna-1_lvd_20261130T120000000Z.csv
    R7-Base Luna-1_lvd_20261130T120000000Z.json

The number of stages does not change the filename. TXT contains separate stage
sections; CSV is one table with `vessel_name` and `stage_number` columns; JSON is
a craft object containing a `stages` array (schema version 2). All formats retain
stage numbers and names; stages with the same name are not merged. Empty created
stages are included with a warning. Unassigned parts are excluded.

Cyrillic characters and spaces are preserved; characters invalid in Windows
filenames are replaced with underscores.

Changing the craft marks the calculation as outdated.

## Calculation limits

This prepares input data; it is not a launch simulator. Ignition delay, thrust
buildup, aerodynamics, residuals and trajectory require separate calibration.
Fuel lines and interstage feeds are not validated automatically: only compatible,
connected supplies may be combined into one LVD tank. Disabled resource flow and
missing propellants are reported as warnings. Unsupported variable engine
performance is not exported as a ready-to-use engine table; masses remain
available.

## Building and validating the R7 craft

Requirements: Python 3, Mono with mcs, and the .NET Framework 4.8 API.

    python3 build.py --ksp-root "/path/to/KSP" --craft "/path/to/KSP/saves/Training_Game/Ships/VAB/R7-Base Luna-1.craft"
    python3 install.py --ksp-root "/path/to/KSP"

Validation uses the real game ConfigNode, the original craft file, and resource
densities/configurations from the installed ModuleManager.ConfigCache. Test
assignments are explicit in tests/Checks.cs; they are not automatic part
assignment behavior in the mod.

Checks cover symmetry, transfers between stages, mass balance, HTP, engine
grouping, exports, and saving/rereading a test copy of the craft. The source
file's SHA-256 is checked before and after the tests; it is not modified.
The test copy and reports are in dist/test-results/.

A separate test profile for a saved R-5.craft is also supported:

    python3 build.py --ksp-root "/path/to/KSP" --craft "/path/to/KSP/saves/Training_Game/Ships/VAB/R-5.craft" --test-output dist/test-results/r5

On installed version 0.1.1, 215 checks passed for an R-5 with 53 parts: two RD-200
boosters, an RD-103 core, an XLR35 upper stage, an AK20 mixture and separate RCS
nitrogen supplies. Assignments are explicit in the test; users still determine
membership in the mod.

This validates the file and API build. Menu interaction in a running VAB and
flight are not part of this test.

## Validation history

Version 0.1.4: combined export of all stages using
`%vessel_name%_lvd_%timestamp%`. Checks cover the R7 craft's total mass balance,
separating stages with identical names, gaps in stage numbers, empty stages,
CSV/JSON escaping and safe filenames. A total of 472 checks passed with the
R7-Base Luna-1 file and installed game configuration. Russian and English
localizations have matching keys (46 keys).

Version 0.1.3: added the vessel-name prefix to TXT, CSV and JSON. Checks cover
Cyrillic names, replacing invalid Windows characters, empty and long names,
and different craft with the same stage number. A total of 259 local model,
persistence, geometry and export checks passed.

Version 0.1.2: fixed clipping at the bottom of the calculation panel. The previous
fixed scroll height did not account for wrapped text and other elements' height,
allowing lower elements to fall outside the visible window. The window and panel
areas now have explicit bounds, and the scroll area fills the available height.

The LVD label and window resizing were added. Version 0.1.2 passed 458 local
checks, including window geometry, resizing, long reports, persistence and the
R7 file. Geometry was checked from 800×600 to 2560×1440 with different status-line
heights. These checks are not a manual mouse-interaction test in the running VAB.

Version 0.1.1 passed 232 model, persistence, API binding, export and R7-Base Luna-1
checks with 49 parts. The 45 Russian and English localization keys were verified
to match.

Rereading a separate .craft copy and part modules from a separate standard .sfs
copy was checked. The .sfs used an existing R7-Base Sputnik-3 from the same career;
the original R7-Base Luna-1 was checked as a .craft file. The source craft and game
save are not modified.

Cache test: 1,000 parts, 100 stages and 10,000 reads of prepared data require
only one initial grouping. This is a local algorithm check, not an FPS
measurement of the running game.

For local checks when the game is unavailable:

    python3 build.py --managed "/path/to/KSP/KSP_x64_Data/Managed" --unit-test

After installation, restart KSP to load the DLL and apply the ModuleManager
patch. The installer does not overwrite the source craft.

## Release packages and CKAN metadata

`release.json` defines version 0.1.4, KSP 1.12.5 compatibility, dependencies
and the exact list of packaged files. A successful build automatically runs
`scripts/package.py`. Its outputs are:

- `dist/LVDStageBuilder-0.1.4.zip`
- `dist/LVDStageBuilder-0.1.4.zip.sha256`
- `dist/LVDStageBuilder-0.1.4.ckan`
- `dist/LVDStageBuilder.version`

CKAN installs only `GameData/LVDStageBuilder` from the ZIP. It contains this mod's DLLs,
resources, version file, README and MIT license. Game and third-party mod
libraries, working settings, saves and backups are excluded.
`NetKAN/LVDStageBuilder.netkan` is prepared for GitHub Releases; its presence alone
does not add the mod to the public CKAN catalog. Metadata URLs use the
`v0.1.4` release tag and are available once that release is published.

After changing `release.json`, synchronize source metadata before building:

```sh
python3 scripts/package.py --sync-metadata
```

## CI/CD

`.github/workflows/ci.yml` runs on pushes, pull requests and manual workflow
runs. It uses GitHub-hosted Ubuntu 24.04, Python 3.12 and Mono/.NET Framework
4.8 references. Official Actions are pinned to verified commit SHAs. Public KSP
API archives, mod dependencies and CKAN schemas are pinned by SHA-256 in `ci.json`.
No private game DLLs or personal access token are required for the build.

To run the same pipeline locally, install Mono (`mcs`, `mono`, `monodis`) and run:

```sh
python3 -m pip install -r requirements-ci.txt
python3 scripts/ci.py check
```

The pipeline recreates `dist/`, runs checks that do not require a live game,
validates metadata and ZIP contents, and writes `dist/ci-report.json`. The report
separately lists integration checks that require real KSP/Unity. The Actions
artifact contains the ZIP, SHA-256 file, `.ckan`, `.version` and report.

To release, update `release.json` and assembly versions, synchronize metadata
with `python3 scripts/package.py --sync-metadata`, commit the changes and push
a matching `vX.Y.Z` tag. The tag must exactly match the manifest version.
Publication requires a successful build triggered by a tag push to this mod's
`belpyro` repository; PRs, forks and manual checks do not publish releases.
A draft is created first, all uploaded file hashes are checked, and only then
is the release made public. Retries may repair a draft but never replace files
in an existing public release.
