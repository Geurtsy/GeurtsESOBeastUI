import argparse
from pathlib import Path
from zipfile import ZipFile

try:
    from lupa.lua51 import LuaError, LuaRuntime
except ImportError:
    raise SystemExit("Install the Lua 5.1 compiler with python -m pip install lupa==2.8.")


def main() -> None:
    parser = argparse.ArgumentParser(description="Compile the Lua files in the ESO add-on archives.")
    parser.add_argument("archives", metavar="ZIP", nargs="+", type=Path)
    args = parser.parse_args()
    compile_chunk = LuaRuntime().eval("function(source, name) assert(loadstring(source, name)) end")

    for path in args.archives:
        count = 0
        with ZipFile(path) as archive:
            for entry in archive.infolist():
                if entry.is_dir() or not entry.filename.lower().endswith(".lua"):
                    continue
                try:
                    source = archive.read(entry).decode("utf-8-sig")
                    compile_chunk(source, "@" + entry.filename)
                except (LuaError, UnicodeDecodeError) as error:
                    raise SystemExit(f"{path.name}: {entry.filename}: {error}") from None
                count += 1
        if not count:
            raise SystemExit(f"{path.name} contains no Lua files.")
        print(f"Lua 5.1 compiled {count} files in {path.name}.")


if __name__ == "__main__":
    main()
