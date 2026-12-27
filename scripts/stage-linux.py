"""Assemble the x64 Linux package from the fresh outputs of package-linux.sh."""

import hashlib
import json
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import zipfile


APP = "ScrcpySeamless.Desktop"
CATALOG = Path("scripts/portable-runtime-linux-x64.json")
OCR_CATALOG = Path("scripts/portable-ocr-linux-x64.json")
SERVER = Path("src/scrcpy/server/build/outputs/apk/release/server-release-unsigned.apk")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def fingerprint(sha, *paths):
    entries = subprocess.check_output(["git", "ls-tree", "-r", "-z", sha, "--", *paths])
    if not entries:
        raise ValueError(f"No source files for {paths}")
    return hashlib.sha256(entries).hexdigest()


def install_platform_tools(work, pins, runtime, notices):
    archive = work / "platform-tools.zip"
    subprocess.run(["curl", "--fail", "--silent", "--show-error", "--location",
                    "--proto", "=https", "-o", archive, pins["Url"]], check=True)
    if digest(archive) != pins["Sha256"]:
        raise ValueError("Unexpected Platform-Tools archive")
    notice = notices / "Android-Platform-Tools-NOTICE.txt"
    adb = runtime / "adb"
    with zipfile.ZipFile(archive) as package:
        adb.write_bytes(package.read("platform-tools/adb"))
        notice.write_bytes(package.read("platform-tools/NOTICE.txt"))
    if digest(notice) != pins["NoticeSha256"]:
        raise ValueError("Unexpected Platform-Tools notice")
    adb.chmod(0o755)


def install_ocr(work, stage):
    source = work / "ocr"
    target = stage / "ocr"
    models = target / "tessdata"
    models.mkdir(parents=True)
    licenses = stage / "licenses"
    shutil.copyfile(source / "tess/LICENSE", licenses / "tesseract-LICENSE.txt")
    shutil.copyfile(source / "lep/leptonica-license.txt", licenses / "leptonica-LICENSE.txt")
    shutil.copy(source / "prefix/bin/tesseract", target)
    catalog = json.loads(OCR_CATALOG.read_bytes())
    base = f"https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/{catalog['Source']}"
    files = {f"{key}.traineddata": value for key, value in catalog["Languages"].items()}
    files["LICENSE"] = catalog["LicenseSha256"]
    for name, expected in files.items():
        path = licenses / "tessdata-fast-LICENSE.txt" if name == "LICENSE" else models / name
        subprocess.run(["curl", "--fail", "--silent", "--show-error", "--location",
                        "--proto", "=https", "-o", path, f"{base}/{name}"], check=True)
        if digest(path) != expected:
            raise ValueError(f"OCR input mismatch: {name}")


def install_preview_libraries(stage):
    catalog = json.loads(CATALOG.read_bytes())
    for name, expected in catalog["PreviewLibraries"].items():
        target = stage / name
        shutil.copyfile(Path("/usr/lib/x86_64-linux-gnu") / name, target)
        if digest(target) != expected:
            raise ValueError(f"Unexpected XCB library: {name}")
    notice = stage / "licenses/libxcb-COPYRIGHT.txt"
    shutil.copyfile("/usr/share/doc/libxcb-res0/copyright", notice)
    if digest(notice) != catalog["PreviewNoticeSha256"]:
        raise ValueError("Unexpected XCB notice")


def install_managed(publish, stage, notices, version):
    deps = json.loads((publish / f"{APP}.deps.json").read_bytes())
    if (f"{APP}/{version}" not in deps["libraries"] or
            not deps["runtimeTarget"]["name"].endswith("/linux-x64")):
        raise ValueError("Wrong Desktop version or target runtime")
    for item in publish.iterdir():
        if item.suffix == ".pdb":
            continue
        if not stat.S_ISREG(item.lstat().st_mode) or not (
            item.name in {APP, "createdump", f"{APP}.deps.json", f"{APP}.runtimeconfig.json"}
            or item.suffix in {".dll", ".so"}
        ):
            raise ValueError(f"Unexpected publish asset: {item}")
        shutil.copy(item, stage)

    # Resolve only the packages selected for this RID, including its .NET runtime.
    assets = Path("src/desktop") / APP / "obj/project.assets.json"
    roots = list(map(Path, json.loads(assets.read_bytes())["packageFolders"]))
    dotnet = notices / "dotnet"
    dotnet.mkdir()
    for library, metadata in deps["libraries"].items():
        if metadata["type"] == "project":
            continue
        name, number = library.removeprefix("runtimepack.").lower().split("/")
        directory = Path(name) / number
        package = next(root / directory for root in roots if (root / directory).is_dir())
        for item in package.iterdir():
            if re.fullmatch(r"license(?:\.(?:md|txt))?|third-party-notices\.txt", item.name, re.I):
                shutil.copyfile(item, dotnet / f"{name}.{number}.{item.name}")


def install_runtime(work, stage, sha):
    catalog = json.loads(CATALOG.read_bytes())
    runtime = stage / "runtime"
    notices = stage / "licenses"
    runtime.mkdir()
    notices.mkdir()
    install_platform_tools(work, catalog["PlatformTools"], runtime, notices)
    for name in ("scrcpy.png", "disconnected.png"):
        shutil.copyfile(Path("src/scrcpy/app/data") / name, runtime / name)
    for name in ("SDL-LICENSE.txt", "FFmpeg-LGPL-2.1.txt", "FFmpeg-LICENSE.md", "dav1d-COPYING.txt"):
        shutil.copyfile(Path("licenses") / name, notices / name)
    shutil.copyfile("src/scrcpy/app/vendor/yyjson/LICENSE", notices / "yyjson-LICENSE.txt")
    client = shutil.copy(work / "install/usr/local/bin/scrcpy", runtime)
    subprocess.run(["patchelf", "--set-rpath", "$ORIGIN", client], check=True)
    shutil.copyfile(SERVER, runtime / "scrcpy-server")
    with zipfile.ZipFile(runtime / "scrcpy-server") as apk:
        apk.getinfo("classes.dex")

    for name in catalog["SourceBinaries"]:
        if ".so." in name:
            library = runtime / name
            shutil.copyfile(work / "deps/prefix/lib" / name, library)
            subprocess.run(["patchelf", "--set-rpath", "$ORIGIN", library], check=True)
    files = {path.name: digest(path) for path in sorted(runtime.iterdir())}
    if set(files) != set(catalog["SourceBinaries"]) | set(catalog["Imports"]):
        raise ValueError("Runtime inventory mismatch")
    for name, pin in catalog["Imports"].items():
        if files[name] != pin["Sha256"]:
            raise ValueError(f"Unexpected import: {name}")
    write_json(runtime / "runtime-manifest.json", {
        "SchemaVersion": 1,
        "SourceSha": sha,
        "NativeSourceFingerprint": fingerprint(sha, "src/scrcpy/app", "src/scrcpy/meson.build",
                                               "scripts/build-linux-deps.sh", str(CATALOG)),
        "ServerSourceFingerprint": fingerprint(sha, "src/scrcpy/server", "src/scrcpy/gradle",
                                               "src/scrcpy/build.gradle", "src/scrcpy/settings.gradle"),
        "Files": files,
        "Origins": {name: "reviewed-import" if name in catalog["Imports"] else "source-built"
                    for name in files},
        "MachineContract": json.loads(Path("spec/desktop-native/runtime-contract.json").read_bytes()),
    })


def main(work, sha, version):
    if (not re.fullmatch(r"[a-f0-9]{40}", sha) or
            not re.fullmatch(r"\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?", version)):
        raise ValueError("Invalid source revision or version")
    stage = work / f"scrcpy-seamless-{version}-linux-x64"
    stage.mkdir()
    install_runtime(work, stage, sha)
    install_ocr(work, stage)
    install_managed(work / "publish", stage, stage / "licenses", version)
    install_preview_libraries(stage)
    shutil.copyfile("LICENSE", stage / "LICENSE")
    shutil.copyfile("scripts/linux-README.txt", stage / "README.txt")
    write_json(stage / "build-provenance.json", {
        "Version": version,
        "SourceSha": sha,
        "RuntimeIdentifier": "linux-x64",
        "DesktopSdk": json.loads(Path("global.json").read_bytes())["sdk"]["version"],
        "LibraryBuildScriptSha256": digest(Path("scripts/build-linux-deps.sh")),
        "CatalogSha256": digest(CATALOG),
        "OcrCatalogSha256": digest(OCR_CATALOG),
        "TesseractSha256": digest(stage / "ocr/tesseract"),
    })
    entries = [f"{digest(path)}  {path.relative_to(stage)}\n"
               for path in sorted(stage.rglob("*")) if path.is_file()]
    (stage / "SHA256SUMS").write_text("".join(entries), encoding="utf-8")
    print(f"{stage.name}: {len(entries)} files plus SHA256SUMS")


if __name__ == "__main__":
    main(Path(sys.argv[1]), sys.argv[2], sys.argv[3])
