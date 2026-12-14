"""Register the two benchmark sidecars on one existing, directory-verified AGY project."""
import argparse
import copy
import json
import os
import re
import tempfile
import uuid
from pathlib import Path
from urllib.parse import unquote, urlsplit

from perf_trace import existing_path


def read_json(path):
    return json.loads(path.read_bytes().decode("utf-8-sig"))


def folder_uri_kind(uri, workspace):
    if not isinstance(uri, str):
        return None
    parts = urlsplit(uri)
    if parts.scheme != "file" or parts.query or parts.fragment:
        return None
    drive_authority = re.fullmatch(r"[A-Za-z]:", parts.netloc) is not None
    if parts.netloc and not drive_authority:
        return None
    local = unquote(parts.netloc + parts.path)
    if re.match(r"^/[A-Za-z]:/", local):
        local = local[1:]
    path = Path(local)
    if not path.is_absolute() or ".." in path.parts:
        return None
    if path != workspace:
        # Windows TEMP and existing project registrations can contain an 8.3 drive path.
        if (os.name != "nt" or not re.fullmatch(r"[A-Za-z]:", path.drive)
                or path.drive.lower() != workspace.drive.lower() or not re.search(r"~\d", local)):
            return None
        try:
            if existing_path(path) != workspace:
                return None
        except (OSError, ValueError, RuntimeError):
            return None
    return "drive-in-authority" if drive_authority else "local"


def project_resources(config, project_id):
    project_id = str(uuid.UUID(project_id))
    path = config / "projects" / (project_id + ".json")
    data = path.read_bytes()
    document = json.loads(data.decode("utf-8-sig"))
    if document.get("id") != project_id:
        raise ValueError(f"Project ID differs from its configuration filename: {project_id}")
    return path, data, document


def repair_workspace_uris(workspace, project_id, service_projects, config, apply=False):
    workspace = existing_path(workspace)
    parent = str(uuid.UUID(project_id))
    allowed_services = {f"bifrost-perf-{parent}-{version}" for version in ("baseline", "candidate")}
    changes = []
    status = []
    ids = [parent, *(str(uuid.UUID(value)) for value in service_projects)]
    if len(ids) != len(set(ids)):
        raise ValueError("Duplicate project ID")
    for project in ids:
        path, before, document = project_resources(config, project)
        service = document.get("sidecar", {}).get("sidecarId")
        if project != parent and service not in allowed_services:
            raise ValueError(f"Unrelated sidecar project: {project}")
        expected = copy.deepcopy(document)
        folders = expected.get("projectResources", {}).get("resources", [])
        matches = [(r, folder_uri_kind(r.get("folderUri"), workspace)) for r in folders]
        matches = [(r, kind) for r, kind in matches if kind]
        if len(matches) != 1:
            raise ValueError(f"Expected exactly one registration for the same local directory in {project}")
        resource, kind = matches[0]
        status.append({"project": project, "folderUri": kind})
        if kind == "local":
            continue
        old = resource["folderUri"]
        resource["folderUri"] = corrected = workspace.as_uri()
        # Keep the original formatting, permissions and all other fields byte for byte.
        def replace(match):
            if json.loads(match[2]) == old:
                return match[1] + json.dumps(corrected).encode("ascii")
            return match[0]
        after = re.sub(rb'("folderUri"\s*:\s*)("(?:[^"\\]|\\.)*")', replace, before)
        if json.loads(after.decode("utf-8-sig")) != expected:
            raise ValueError(f"Unable to isolate the one folder URI in {project}")
        changes.append((path, before, after))
    if apply:
        # A concurrent change is left intact. Rerunning also accepts files already corrected.
        for path, before, after in changes:
            with tempfile.NamedTemporaryFile(dir=path.parent, suffix=".tmp", delete=False) as f:
                temp = Path(f.name)
                try:
                    f.write(after)
                    f.flush()
                    os.fsync(f.fileno())
                except BaseException:
                    f.close()
                    temp.unlink(missing_ok=True)
                    raise
            try:
                if path.read_bytes() != before:
                    raise RuntimeError(f"Project configuration changed concurrently: {path.name}")
                if os.name == "nt":
                    import ctypes
                    # ReplaceFile preserves the replaced Windows file's ACL and attributes.
                    replace_file = ctypes.WinDLL("kernel32", use_last_error=True).ReplaceFileW
                    replace_file.argtypes = (ctypes.c_wchar_p, ctypes.c_wchar_p, ctypes.c_wchar_p,
                                             ctypes.c_uint32, ctypes.c_void_p, ctypes.c_void_p)
                    if not replace_file(str(path), str(temp), None, 0, None, None):
                        raise ctypes.WinError(ctypes.get_last_error())
                else:
                    os.chmod(temp, path.stat().st_mode)
                    os.replace(temp, path)
            finally:
                temp.unlink(missing_ok=True)
    return {"state": "applied" if apply else "checked", "workspace": str(workspace),
            "changed" if apply else "wouldChange": len(changes), "inspected": status}


def is_generated_registration(config_dir, name, value):
    if not isinstance(value, dict) or set(value) - {"projectId", "enabled", "schemaVersion"}:
        return False
    try:
        project_id = str(uuid.UUID(value["projectId"]))
        project = read_json(config_dir / "projects" / (project_id + ".json"))
    except (KeyError, ValueError, TypeError, OSError):
        return False
    return project.get("id") == project_id and project.get("sidecar", {}).get("sidecarId") == name


def check_targets(workspace, project_id, config):
    project = str(uuid.UUID(project_id))
    if repair_workspace_uris(workspace, project, (), config)["wouldChange"]:
        raise ValueError("Check the parent project's local folder URI before dispatch")
    services = read_json(config / "config.json").get("sidecars", {})
    targets = {}
    for version in ("baseline", "candidate"):
        entry = services.get(f"bifrost-perf-{project}-{version}") or {}
        selected = entry.get("projectId")
        if entry.get("enabled") is not True:
            state = "inactive"
        elif selected != project:
            state = "different-project"
        else:
            state = "ready"
        targets[version] = {"state": state, "projectId": selected}
    return {"state": "ready" if all(t["state"] == "ready" for t in targets.values()) else "blocked",
            "expectedProjectId": project, "targets": targets}


def change_registration(path, entries, remove):
    for _ in range(3):
        before = path.read_bytes()
        document = json.loads(before.decode("utf-8-sig"))
        services = document.setdefault("sidecars", {})
        changed = False
        for name, expected in entries.items():
            value = services.get(name)
            if value is not None and value != expected and not (
                remove and is_generated_registration(path.parent, name, value)
            ):
                raise ValueError(f"Existing sidecar registration has changed: {name}")
            if remove and name in services:
                del services[name]
                changed = True
            elif not remove and value is None:
                services[name] = expected
                changed = True
        if not changed:
            return
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False, suffix=".tmp") as f:
            temporary = Path(f.name)
            try:
                f.write((json.dumps(document, ensure_ascii=False, indent=2) + "\n").encode())
                f.flush()
                os.fsync(f.fileno())
            except BaseException:
                f.close()
                temporary.unlink(missing_ok=True)
                raise
        try:
            if path.read_bytes() != before:
                continue
            os.replace(temporary, path)
            return
        finally:
            temporary.unlink(missing_ok=True)
    raise RuntimeError("Antigravity configuration changed during registration. Retry.")


def workspace_server_name(workspace, version, spec):
    prefix = "bifrost_perf_" + version
    server = spec.get("env", {}).get("HARNESSBRIDGE_MCP_SERVER", prefix)
    config_path = workspace / ".agents" / "mcp_config.json"
    if server == prefix and not config_path.exists():
        return server  # Profiles created before the workspace MCP configuration moved here.
    if not isinstance(server, str) or not re.fullmatch(prefix + r"(?:_[0-9a-f]{16})?", server):
        raise ValueError(f"Unexpected {version} MCP server name")
    entry = read_json(config_path).get("mcpServers", {}).get(server, {})
    args = entry.get("args", [])
    if (Path(entry.get("command", "")) != Path(spec["command"]) or len(args) < 4
            or args[:3] != ["--side", "antigravity", "--data"]
            or Path(args[3]).resolve() != workspace / "data" / version
            or entry.get("env", {}).get("HARNESSBRIDGE_MCP_SERVER", prefix) != server):
        raise ValueError(f"The {version} sidecar and workspace MCP registration must select the same server, executable and data directory")
    return server


def configure(workspace, project_id, config, remove, service_projects=()):
    workspace = existing_path(workspace)
    project_id = str(uuid.UUID(project_id))
    _, _, project = project_resources(config, project_id)
    resources = project.get("projectResources", {}).get("resources", [])
    kinds = {folder_uri_kind(r.get("folderUri"), workspace) for r in resources}
    if "local" not in kinds and not (remove and "drive-in-authority" in kinds):
        if "drive-in-authority" in kinds:
            raise ValueError("Windows drive is in the file URI authority. Check the registration with check-workspace before starting sidecars.")
        raise ValueError("Antigravity project has not registered the exact benchmark workspace")
    plugin = workspace / ".agents" / "plugins" / "bifrost-perf"
    service_names = set()
    for service_project in service_projects:
        _, _, child = project_resources(config, service_project)
        name = child.get("sidecar", {}).get("sidecarId")
        if name not in {f"bifrost-perf-{project_id}-baseline", f"bifrost-perf-{project_id}-candidate"} or name in service_names:
            raise ValueError("Unexpected or duplicate benchmark sidecar project")
        if not any(folder_uri_kind(r.get("folderUri"), workspace) == "local" for r in child.get("projectResources", {}).get("resources", [])):
            raise ValueError("The registered sidecar project has a different local workspace")
        service_names.add(name)
    entries = {}
    manifests = {}
    for version in ("baseline", "candidate"):
        name = f"bifrost-perf-{project_id}-{version}"
        spec = read_json(plugin / "sidecars" / version / "sidecar.json")
        executable = Path(spec["command"])
        args = spec["args"]
        if executable.name != "HarnessBridge.Mcp.exe" or not executable.is_absolute() or not executable.is_file():
            raise ValueError("The configured benchmark executable is missing")
        if len(args) != 3 or args[:2] != ["--antigravity-sidecar", "--data"] or Path(args[2]).resolve() != workspace / "data" / version:
            raise ValueError("Unexpected sidecar data directory or arguments")
        scoped = {"display_name": f"Bifrost benchmark ({version})", "command": str(executable),
                  "args": args, "restart_policy": "always"}
        target = config / "sidecars" / name / "sidecar.json"
        legacy = scoped.copy()
        named = {**legacy, "env": {"HARNESSBRIDGE_MCP_SERVER": workspace_server_name(workspace, version, spec)}}
        scoped["env"] = {**named["env"], "HARNESSBRIDGE_ANTIGRAVITY_PROJECT_ID": project_id}
        existing = read_json(target) if target.exists() else None
        if remove and existing in (legacy, named):
            scoped = existing
        if existing is not None and existing != scoped:
            raise ValueError(f"Existing manifest has changed: {target}")
        manifests[target] = scoped
        # agentapi creates the conversation in this project. A sidecar's service project can
        # mount the very same folder while applying a different set of project permissions.
        entries[name] = {"enabled": True, "projectId": project_id}
    if not remove:
        for target, spec in manifests.items():
            if target.exists():
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            with target.open("x", encoding="utf-8") as f:
                json.dump(spec, f, indent=2)
    if remove:
        for target, spec in manifests.items():
            if target.exists() and read_json(target) == spec:
                target.unlink()
            if target.parent.is_dir() and not any(target.parent.iterdir()):
                try:
                    target.parent.rmdir()
                except OSError as error:
                    # The desktop can hold its manifest directory open until the next rescan.
                    if getattr(error, "winerror", None) not in (32, 145):
                        raise
    change_registration(config / "config.json", entries, remove)
    return {"project": project_id, "workspace": str(workspace), "state": "removed" if remove else "registered",
            "sidecars": list(entries)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("add", "remove", "check-workspace", "repair-workspace", "check-targets"))
    parser.add_argument("workspace", type=Path)
    parser.add_argument("project")
    parser.add_argument("--config-dir", type=Path, default=Path.home() / ".gemini" / "config")
    parser.add_argument("--service-project", action="append", default=[], help="Existing benchmark sidecar project ID to check alongside its parent")
    args = parser.parse_args()
    if args.action in ("check-workspace", "repair-workspace"):
        result = repair_workspace_uris(args.workspace, args.project, args.service_project, args.config_dir, args.action == "repair-workspace")
    elif args.action == "check-targets":
        result = check_targets(args.workspace, args.project, args.config_dir)
    else:
        result = configure(args.workspace, args.project, args.config_dir, args.action == "remove", args.service_project)
    print(json.dumps(result))
    if args.action == "check-targets" and result["state"] != "ready":
        raise SystemExit(1)
