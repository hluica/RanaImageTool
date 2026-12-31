#!/usr/bin/env bash
# Validates package identity, metadata, contents, and resolved dependency versions.
set -euo pipefail

fail() {
  printf '::error::%s\n' "$*" >&2
  exit 1
}

package_path="${1:?usage: verify-nupkg.sh <path-to-nupkg> [expected-version] [expected-commit]}"
[[ -f "$package_path" ]] || fail "Package file was not found: $package_path"

if [[ -n "${2:-}" ]]; then
  expected_version="$2"
else
  [[ -f RanaImageTool.csproj ]] || fail "RanaImageTool.csproj was not found; pass the expected version explicitly."
  expected_version="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' RanaImageTool.csproj | head -n 1 | tr -d '[:space:]')"
fi
[[ -n "$expected_version" ]] || fail "Could not determine the expected package version."

expected_commit="${3:-${GITHUB_SHA:-}}"
if [[ -z "$expected_commit" ]]; then
  expected_commit="$(git rev-parse HEAD 2>/dev/null || true)"
fi
[[ "$expected_commit" =~ ^[0-9a-f]{40}$ ]] || fail "Expected commit must be a 40-character lowercase Git SHA; got '$expected_commit'."
if [[ -n "${GITHUB_SHA:-}" && "$expected_commit" != "$GITHUB_SHA" ]]; then
  fail "Expected commit '$expected_commit' does not match GITHUB_SHA '$GITHUB_SHA'."
fi
if head_commit="$(git rev-parse HEAD 2>/dev/null)" && [[ "$head_commit" != "$expected_commit" ]]; then
  fail "Expected commit '$expected_commit' does not match git HEAD '$head_commit'."
fi

python3 - "$package_path" "$expected_version" "$expected_commit" <<'PY'
import json
import re
import sys
import xml.etree.ElementTree as ET
import zipfile

package_path, expected_version, expected_commit = sys.argv[1:4]

def fail(message):
    print(f'::error::{message}', file=sys.stderr)
    raise SystemExit(1)

def local_name(tag):
    return tag.rsplit('}', 1)[-1]

def child(parent, name):
    for node in list(parent):
        if local_name(node.tag) == name:
            return node
    return None

try:
    archive = zipfile.ZipFile(package_path)
except zipfile.BadZipFile as exc:
    fail(f'Package is not a valid zip archive: {exc}')

with archive:
    bad_member = archive.testzip()
    if bad_member is not None:
        fail(f'Package member failed CRC validation: {bad_member}')
    names = archive.namelist()
    name_set = set(names)
    lower_names = [name.lower() for name in names]

    for required in ('LICENSE', 'README.md', 'THIRD-PARTY-NOTICES.md'):
        if required not in name_set:
            fail(f'Package root is missing required file: {required}')
    for required in ('tools/net10.0/any/DotnetToolSettings.xml', 'tools/net10.0/any/RanaImageTool.deps.json'):
        if required not in name_set:
            fail(f'Package is missing required tool file: {required}')

    for forbidden in ('sixlabors.lic',):
        if any(name.lower().endswith('/' + forbidden) or name.lower() == forbidden for name in lower_names):
            fail(f'Package must not contain {forbidden}.')
    if any('.docs-local' in name or '/tests/' in name or name.startswith('tests/') or 'RanaImageTool.Tests' in name for name in names):
        fail('Package contains repository-only or test files.')

    for required in ('LICENSE', 'README.md', 'THIRD-PARTY-NOTICES.md'):
        if archive.getinfo(required).file_size == 0:
            fail(f'Package file is empty: {required}')

    nuspec_names = [name for name in names if name.lower().endswith('.nuspec') and '/' not in name]
    if len(nuspec_names) != 1:
        fail(f'Expected exactly one root nuspec, found {len(nuspec_names)}.')
    nuspec_name = nuspec_names[0]
    try:
        root = ET.fromstring(archive.read(nuspec_name))
    except ET.ParseError as exc:
        fail(f'Could not parse {nuspec_name}: {exc}')
    metadata = child(root, 'metadata')
    if metadata is None:
        fail('Nuspec has no metadata element.')

    expected = {
        'id': 'RanaImageTool',
        'version': expected_version,
        'authors': 'hluica',
        'description': 'A .NET CLI for batch image scanning, JPEG/WebP to PNG conversion, and PPI metadata editing.',
        'projectUrl': 'https://github.com/hluica/RanaImageTool',
        'readme': 'README.md',
    }
    for field, wanted in expected.items():
        node = child(metadata, field)
        actual = (node.text or '').strip() if node is not None else ''
        if actual != wanted:
            fail(f'Nuspec metadata {field} is {actual!r}; expected {wanted!r}.')

    license_node = child(metadata, 'license')
    if license_node is None or (license_node.text or '').strip() != 'MIT' or license_node.attrib.get('type') != 'expression':
        fail('Nuspec must declare <license type="expression">MIT</license>.')

    repository = child(metadata, 'repository')
    if repository is None:
        fail('Nuspec is missing repository metadata.')
    if repository.attrib.get('url') != 'https://github.com/hluica/RanaImageTool.git':
        fail(f'Nuspec repository URL is {repository.attrib.get("url")!r}.')
    if repository.attrib.get('type') != 'git':
        fail(f'Nuspec repository type is {repository.attrib.get("type")!r}; expected git.')
    actual_commit = repository.attrib.get('commit', '')
    if not re.fullmatch(r'[0-9a-f]{40}', actual_commit):
        fail(f'Nuspec repository commit is not a 40-character lowercase SHA: {actual_commit!r}.')
    if actual_commit != expected_commit:
        fail(f'Nuspec repository commit {actual_commit} does not equal build commit {expected_commit}.')

    try:
        deps = json.loads(archive.read('tools/net10.0/any/RanaImageTool.deps.json'))
    except Exception as exc:
        fail(f'Could not parse RanaImageTool.deps.json: {exc}')

    package_keys = set()
    for section in ('targets', 'libraries'):
        for target in deps.get(section, {}).values():
            if isinstance(target, dict):
                package_keys.update(key for key in target if '/' in key)

    required_packages = {
        'ExifLibNet': '2.1.4',
        'Microsoft.Extensions.DependencyInjection': '11.0.1',
        'Microsoft.Extensions.DependencyInjection.Abstractions': '11.0.1',
        'Microsoft.IO.RecyclableMemoryStream': '4.0.1',
        'SixLabors.ImageSharp': '4.1.4',
        'Spectre.Console': '0.58.0',
        'Spectre.Console.Cli': '0.58.0',
        'Spectre.Console.Ansi': '0.58.0',
        'System.IO.Hashing': '11.0.1',
    }
    for package_id, version in required_packages.items():
        key = f'{package_id}/{version}'
        if key not in package_keys:
            fail(f'Dependency file is missing {key}.')
        other_versions = sorted(key for key in package_keys if key.startswith(package_id + '/') and key != f'{package_id}/{version}')
        if other_versions:
            fail(f'Dependency file contains unexpected versions for {package_id}: {other_versions}')

print(f'Package {package_path} verified: id=RanaImageTool version={expected_version} commit={expected_commit}.')
PY
