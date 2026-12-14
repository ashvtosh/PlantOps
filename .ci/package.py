"""Package a publish directory with portable ZIP paths and a strict private-file check."""
from pathlib import Path
import sys
import zipfile

source, target = map(Path, sys.argv[1:])
target.parent.mkdir(parents=True, exist_ok=True)
with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as archive:
    for path in sorted(source.rglob("*")):
        if not path.is_file():
            continue
        relative = path.relative_to(source)
        if any(part in {".local", ".git", "node_modules"} or part.startswith(".env") for part in relative.parts) or path.name == "appsettings.Local.json":
            raise ValueError("Private or development-only file in publish directory")
        archive.write(path, relative.as_posix())
print("Application package created without private settings.")
