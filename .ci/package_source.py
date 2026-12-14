"""Build the assessment source ZIP from an explicit allowlist, never local state."""
from pathlib import Path
import hashlib
import json
import zipfile

ROOT = Path(__file__).resolve().parents[1]
TARGET = ROOT.parent / "plantops-submission.zip"
DIRECTORIES = {".ci", ".config", "backend", "database", "docs", "frontend", "infra", "scripts", "tests"}
ROOT_FILES = {".dockerignore", ".env.example", ".gitignore", ".gitattributes", "azure-pipelines.yml", "compose.yaml", "global.json", "NuGet.Config", "PlantOps.sln", "README.md"}
EXCLUDED = {"bin", "obj", "node_modules", "dist", ".local", ".git", ".keys", "TestResults", "__pycache__"}


def permitted(relative):
    if len(relative.parts) == 1:
        return relative.name in ROOT_FILES
    if relative.parts[0] not in DIRECTORIES:
        return False
    if any(part in EXCLUDED for part in relative.parts):
        return False
    name = relative.name.lower()
    return not (name.startswith(".env") or name == "appsettings.local.json"
                or name.endswith((".log", ".trx", ".pyc", ".user", ".suo"))
                or name.startswith("demo-accounts") or name == "bootstrap-secrets.json")


def main():
    files = []
    # Prune generated directories before descending, including large private SDK caches.
    import os
    for base, directories, names in os.walk(ROOT):
        relative_base = Path(base).relative_to(ROOT)
        directories[:] = [d for d in directories if d not in EXCLUDED and
                          (relative_base.parts or d in DIRECTORIES)]
        for name in names:
            path = Path(base) / name
            relative = path.relative_to(ROOT)
            if permitted(relative):
                if path.is_symlink():
                    raise ValueError("Symbolic links are not accepted in the source package")
                files.append((relative.as_posix(), path))
    with zipfile.ZipFile(TARGET, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, path in sorted(files):
            archive.write(path, "plant-ops/" + name)
    with zipfile.ZipFile(TARGET) as archive:
        if archive.testzip() is not None:
            raise ValueError("ZIP integrity check failed")
        for name in archive.namelist():
            if not permitted(Path(*name.split("/")[1:])):
                raise ValueError("Disallowed entry in source package")
    receipt = {"file": TARGET.name, "sourceFiles": len(files),
               "sha256": hashlib.sha256(TARGET.read_bytes()).hexdigest(),
               "excludedPrivateState": True}
    (ROOT.parent / "plantops-submission-manifest.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(f"Source ZIP verified: {len(files)} files; local credentials and generated directories excluded.")


if __name__ == "__main__":
    main()
