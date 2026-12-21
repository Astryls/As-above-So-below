"""Build the ramps DLL against references built from pinned Vehicle Framework source."""

import hashlib
from pathlib import Path
import shutil
import subprocess
import tempfile


VEHICLE_FRAMEWORK_URL = "https://github.com/SmashPhil/Vehicle-Framework.git"
VEHICLE_FRAMEWORK_COMMIT = "026420b564328bf25106b96cb9427330319158b5"
RIMWORLD_REFERENCE_VERSION = "1.7.5011-unstable"
REFERENCE_DLLS = ("Vehicles.dll", "SmashTools.dll", "SmashTools.PathFinder.dll", "CoreLib.dll")
ASSEMBLY_DIR = Path("1.7/Assemblies")
ROOT = Path(__file__).resolve().parents[1]


def build_references(dest):
    with tempfile.TemporaryDirectory(prefix="vehicle-framework-") as temp:
        checkout = Path(temp)
        subprocess.run(["git", "init", "--quiet"], cwd=checkout, check=True)
        subprocess.run(["git", "remote", "add", "origin", VEHICLE_FRAMEWORK_URL], cwd=checkout, check=True)
        subprocess.run(["git", "fetch", "--depth", "1", "origin", VEHICLE_FRAMEWORK_COMMIT], cwd=checkout, check=True)
        subprocess.run(["git", "checkout", "--quiet", "--detach", "FETCH_HEAD"], cwd=checkout, check=True)
        subprocess.run(["git", "submodule", "update", "--init", "--depth", "1"], cwd=checkout, check=True)

        props = checkout / "Directory.Build.props"
        contents = props.read_text()
        floating_version = 'Version="1.7.*-*"'
        if contents.count(floating_version) != 1:
            raise ValueError("Expected one floating RimWorld reference in Vehicle Framework's Directory.Build.props")
        props.write_text(contents.replace(floating_version, f'Version="{RIMWORLD_REFERENCE_VERSION}"'))
        subprocess.run(
            [
                "dotnet", "build", "Source/Vehicles/Vehicles.sln", "-c", "Debug",
                "-p:UseKrafsPackageRef=true", "-p:IncrementVersion=false", "-p:UpdateLocalization=false",
            ],
            cwd=checkout,
            check=True,
        )

        dest.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=dest.parent.parent) as staging:
            staged_refs = Path(staging) / "refs"
            assemblies = staged_refs / ASSEMBLY_DIR
            assemblies.mkdir(parents=True)
            for name in REFERENCE_DLLS:
                shutil.copyfile(checkout / ASSEMBLY_DIR / name, assemblies / name)
            if dest.exists():
                shutil.rmtree(dest)
            staged_refs.rename(dest)


def main():
    # A build recipe change invalidates the references for both local builds and CI.
    key = hashlib.sha256(Path(__file__).read_bytes()).hexdigest()
    refs = ROOT / ".rimworld-ci" / "vehicle-framework" / key
    assemblies = refs / ASSEMBLY_DIR
    if all((assemblies / name).is_file() and (assemblies / name).stat().st_size for name in REFERENCE_DLLS):
        print("Using cached Vehicle Framework compile references", flush=True)
    else:
        print(f"Building Vehicle Framework compile references from {VEHICLE_FRAMEWORK_COMMIT}", flush=True)
        build_references(refs)
    subprocess.run(
        [
            "dotnet", "build", "Source/VehicleRamps/AASBVehicleRamps.csproj", "-c", "Release",
            "--no-incremental", f"-p:VehicleFrameworkDir={refs}",
        ],
        cwd=ROOT,
        check=True,
    )


if __name__ == "__main__":
    main()
