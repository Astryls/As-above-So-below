# Building the mod

Both the development package and release package build the two mod assemblies
from source. Install Git, Python 3 and .NET SDK 10.0.402 to reproduce the build
locally. A clean checkout needs access to GitHub and NuGet. It does not need
RimWorld or Steam installed.

From the mod root, run the shared packager from a
[HighDensityHydroponics checkout at the pinned commit](https://github.com/ZadesSC/HighDensityHydroponics/tree/86aad59d8a89a3b63410c409a0579aeae7f08b84).

```sh
python3 /path/to/HighDensityHydroponics/tools/ci/rimworld_build.py build
```

The command builds the core and vehicle ramps DLLs and writes the installable
ZIP and checksum to `dist/`. GitHub's automatic source ZIP has no built DLLs.

The core uses the pinned RimWorld and Harmony packages in
[ModSource.csproj](../Source/ModSource.csproj). The ramps build uses the fresh
core DLL and four compile references from
[Vehicle Framework 1.7.2537](https://github.com/SmashPhil/Vehicle-Framework/tree/026420b564328bf25106b96cb9427330319158b5)
and its pinned DevTools submodule. The
[build recipe](../Tools/build_vehicle_ramps.py) pins the game reference package
for that checkout and builds it in a temporary directory.

Development CI caches the four Vehicle Framework DLLs under
`.rimworld-ci/vehicle-framework/`, with a key that varies by build recipe,
runner platform and SDK. Local builds reuse that directory. Delete it to
rebuild the references. Releases build the references from a clean checkout.
The package includes only the two mod DLLs. The Vehicle Framework integration
still requires Vehicle Framework at runtime.
