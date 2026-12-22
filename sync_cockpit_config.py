"""Update only Cockpit network integration fields; no credential-store access."""
import json
import os
import sys
import tempfile
from pathlib import Path

def main():
    path, port_text, action, *apps = sys.argv[1:]
    port = int(port_text)
    if not 0 < port < 65536 or action not in ("check", "write"):
        raise ValueError("invalid sync arguments")
    path = Path(path)
    before = path.read_bytes()
    data = json.loads(before.decode("utf-8-sig"))
    fields = {"global_proxy_enabled": True, "global_proxy_url": f"http://127.0.0.1:{port}",
              "antigravity_launch_on_switch": False}
    if apps:
        if len(apps) != 3 or not all(Path(app).is_file() for app in apps):
            raise ValueError("invalid application paths")
        fields.update(zip(("antigravity_app_path", "antigravity_cli_path", "vscode_app_path"), apps))
    if all(type(data.get(k)) is type(v) and data.get(k) == v for k, v in fields.items()):
        return 0
    if action == "check":
        return 3
    data.update(fields)
    tmp = None
    try:
        with tempfile.NamedTemporaryFile("w", dir=path.parent, encoding="utf-8", delete=False) as out:
            tmp = Path(out.name)
            json.dump(data, out, ensure_ascii=False, indent=2, allow_nan=False)
            out.write("\n")
            out.flush()
            os.fsync(out.fileno())
        if path.read_bytes() != before:
            raise RuntimeError("Cockpit settings changed concurrently; retry.")
        os.replace(tmp, path)
    finally:
        if tmp:
            tmp.unlink(missing_ok=True)
    return 0

if __name__ == "__main__":
    sys.exit(main())