#!/usr/bin/env python3
"""Check extension manifests: every referenced file exists, versions match.

Usage:
    check-manifests.py [--version-file VERSION] <extension-dir> [...]

With no extension dir, both bundled extensions are checked
(browser-extension and browser-extension-firefox, relative to the repo
root = the parent of this script's folder). Read-only: parses
manifest.json (plus local src/href references inside referenced HTML
pages) and checks existence of the referenced paths. If a version file
is given (or a VERSION file exists at the repo root), each manifest's
"version" must equal it exactly.

Exit codes: 0 = all OK, 1 = a check failed, 2 = usage/input error.
"""
import json
import os
import re
import sys

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_DIRS = ["browser-extension", "browser-extension-firefox"]


def referenced_paths(manifest):
    paths = []

    def add(value):
        if isinstance(value, str) and value and not value.startswith("__MSG_"):
            paths.append(value)

    def add_icons(icons):
        if isinstance(icons, dict):
            for v in icons.values():
                add(v)
        else:
            add(icons)

    action = manifest.get("action", {}) or {}
    add(action.get("default_popup"))
    add_icons(action.get("default_icon"))
    add_icons(manifest.get("icons"))
    bg = manifest.get("background", {}) or {}
    add(bg.get("service_worker"))
    add(bg.get("page"))
    for v in bg.get("scripts") or []:
        add(v)
    add(manifest.get("options_page"))
    add((manifest.get("options_ui") or {}).get("page"))
    add(manifest.get("devtools_page"))
    add((manifest.get("side_panel") or {}).get("default_path"))
    for page in (manifest.get("sandbox") or {}).get("pages") or []:
        add(page)
    for page in (manifest.get("chrome_url_overrides") or {}).values():
        add(page)
    for rule in (manifest.get("declarative_net_request") or {}).get(
            "rule_resources") or []:
        add((rule or {}).get("path"))
    for cs in manifest.get("content_scripts") or []:
        for v in cs.get("js") or []:
            add(v)
        for v in cs.get("css") or []:
            add(v)
    for war in manifest.get("web_accessible_resources") or []:
        if isinstance(war, dict):
            for v in war.get("resources") or []:
                add(v)
        else:
            add(war)
    if manifest.get("default_locale"):
        paths.append(os.path.join("_locales", manifest["default_locale"],
                                  "messages.json"))
    return paths


def msg_keys(manifest):
    """__MSG_key__ placeholders used anywhere in the manifest."""
    return sorted(set(re.findall(r"__MSG_([A-Za-z0-9_@]+)__",
                                 json.dumps(manifest))))


HTML_REF = re.compile(r"""(?:src|href)\s*=\s*["']([^"']+)["']""", re.I)


def html_references(ext_dir, rel_html):
    """Local files referenced by an HTML page inside the extension."""
    full = os.path.join(ext_dir, rel_html)
    if not os.path.isfile(full):
        return []
    with open(full, encoding="utf-8", errors="replace") as fh:
        text = fh.read()
    refs = []
    base = os.path.dirname(rel_html)
    for ref in HTML_REF.findall(text):
        ref = ref.split("#", 1)[0].split("?", 1)[0].strip()
        if not ref or "://" in ref or ref.startswith(
                ("data:", "mailto:", "chrome:", "about:", "javascript:")):
            continue
        refs.append(os.path.normpath(os.path.join(base, ref)))
    return refs


def check(ext_dir, expected_version):
    """Return (version, problems) for one extension directory."""
    problems = []
    manifest_path = os.path.join(ext_dir, "manifest.json")
    if not os.path.isfile(manifest_path):
        return "?", [f"manifest.json not found in {ext_dir}"]
    try:
        with open(manifest_path, encoding="utf-8") as fh:
            manifest = json.load(fh)
    except (OSError, ValueError) as exc:
        return "?", [f"manifest.json unreadable: {exc}"]

    version = manifest.get("version", "?")
    if expected_version is not None and version != expected_version:
        problems.append(
            f"version {version} != VERSION {expected_version}")

    refs = referenced_paths(manifest)
    for rel in list(refs):
        if rel.lower().endswith((".html", ".htm")):
            refs.extend(html_references(ext_dir, rel))
    for path in sorted(set(refs)):
        if "*" in path:
            continue
        if not os.path.isfile(os.path.join(ext_dir, path)):
            problems.append(f"missing referenced file: {path}")

    keys = msg_keys(manifest)
    if keys:
        locale = manifest.get("default_locale")
        if not locale:
            problems.append("__MSG_* used but no default_locale set")
        else:
            messages_path = os.path.join(
                ext_dir, "_locales", locale, "messages.json")
            if os.path.isfile(messages_path):
                try:
                    with open(messages_path, encoding="utf-8") as fh:
                        messages = json.load(fh)
                except (OSError, ValueError) as exc:
                    problems.append(f"_locales/{locale}/messages.json "
                                    f"unreadable: {exc}")
                else:
                    for key in keys:
                        if key not in messages:
                            problems.append(
                                f"__MSG_{key}__ not defined in "
                                f"_locales/{locale}/messages.json")
    return version, problems


def main(argv):
    args = argv[1:]
    version_file = None
    dirs = []
    i = 0
    while i < len(args):
        if args[i] == "--version-file":
            if i + 1 >= len(args):
                print(__doc__)
                return 2
            version_file = args[i + 1]
            i += 2
        elif args[i] in ("-h", "--help"):
            print(__doc__)
            return 0
        else:
            dirs.append(args[i])
            i += 1
    if not dirs:
        dirs = [os.path.join(REPO_ROOT, d) for d in DEFAULT_DIRS]
    if version_file is None:
        candidate = os.path.join(REPO_ROOT, "VERSION")
        if os.path.isfile(candidate):
            version_file = candidate
    expected_version = None
    if version_file is not None:
        try:
            with open(version_file, encoding="utf-8") as fh:
                expected_version = fh.read().strip()
        except OSError as exc:
            print(f"FAIL cannot read version file {version_file}: {exc}")
            return 2
        if not expected_version:
            print(f"FAIL version file {version_file} is empty")
            return 2

    failed = False
    for ext_dir in dirs:
        version, problems = check(ext_dir, expected_version)
        label = os.path.relpath(ext_dir, REPO_ROOT) \
            if os.path.isabs(ext_dir) else ext_dir
        if problems:
            failed = True
            print(f"FAIL {label} (version {version}):")
            for problem in problems:
                print(f"  - {problem}")
        else:
            suffix = (f", matches VERSION {expected_version}"
                      if expected_version else "")
            print(f"OK   {label} (version {version}{suffix}): "
                  "all referenced files exist")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
