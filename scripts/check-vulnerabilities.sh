#!/usr/bin/env bash
# Audits both projects for known NuGet vulnerabilities, including transitive packages.
set -euo pipefail

projects=(
  "RanaImageTool.csproj"
  "tests/RanaImageTool.Tests/RanaImageTool.Tests.csproj"
)

fail() {
  printf '::error::%s\n' "$*" >&2
  exit 1
}

work_dir="$(mktemp -d)"
trap 'rm -rf "$work_dir"' EXIT

for project in "${projects[@]}"; do
  [[ -f "$project" ]] || fail "Project for vulnerability audit was not found: $project"
  report="$work_dir/$(basename "$project").vulnerabilities.json"
  errors="$work_dir/$(basename "$project").vulnerabilities.err"
  if ! dotnet list "$project" package --vulnerable --include-transitive --format json --no-restore >"$report" 2>"$errors"; then
    cat "$errors" >&2
    fail "Vulnerability audit command failed for $project."
  fi
  python3 - "$project" "$report" <<'PY'
import json
import sys

project, report = sys.argv[1], sys.argv[2]
try:
    with open(report, encoding='utf-8') as handle:
        data = json.load(handle)
except Exception as exc:
    print(f'::error::Could not parse vulnerability report for {project}: {exc}', file=sys.stderr)
    raise SystemExit(1)

findings = []
for item in data.get('projects', []):
    for framework in item.get('frameworks', []):
        for section in ('topLevelPackages', 'transitivePackages'):
            for package in framework.get(section, []):
                for advisory in package.get('vulnerabilities', []):
                    findings.append((package.get('id', '?'), package.get('resolvedVersion', '?'), advisory.get('severity', '?'), advisory.get('advisoryurl', '?')))
if findings:
    for package, version, severity, url in findings:
        print(f'::error::Vulnerable package in {project}: {package} {version} ({severity}) {url}', file=sys.stderr)
    raise SystemExit(1)
print(f'No known vulnerabilities found in {project}.')
PY
done

printf 'Vulnerability audit completed for %d project(s).\n' "${#projects[@]}"
