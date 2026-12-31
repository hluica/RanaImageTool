#!/usr/bin/env bash
# Checks that a release tag is an annotated tag matching the project version and current commit.
set -euo pipefail

fail() {
  printf '::error::%s\n' "$*" >&2
  exit 1
}

tag="${1:-${GITHUB_REF_NAME:-}}"
[[ -n "$tag" ]] || fail "No tag was supplied and GITHUB_REF_NAME is empty."

[[ "$tag" == v* ]] || fail "Release tag '$tag' must begin with a lowercase 'v'."
[[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+([-.+][0-9A-Za-z.-]+)?$ ]] || fail "Release tag '$tag' is not a supported v-prefixed version tag."
[[ -f RanaImageTool.csproj ]] || fail "RanaImageTool.csproj was not found in the current directory."

version="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' RanaImageTool.csproj | head -n 1 | tr -d '[:space:]')"
[[ -n "$version" ]] || fail "Could not read <Version> from RanaImageTool.csproj."
[[ "$tag" == "v$version" ]] || fail "Tag '$tag' does not match project version '$version' (expected 'v$version')."

git rev-parse --verify --quiet "refs/tags/$tag" >/dev/null || fail "Tag '$tag' does not exist in this checkout."
object_type="$(git cat-file -t "refs/tags/$tag")"
[[ "$object_type" == tag ]] || fail "Tag '$tag' is a $object_type object; an annotated tag is required."

tag_commit="$(git rev-parse "refs/tags/$tag^{commit}")"
head_commit="$(git rev-parse HEAD)"
[[ "$tag_commit" == "$head_commit" ]] || fail "Tag '$tag' points to $tag_commit, but HEAD is $head_commit."

printf 'Release tag %s matches project version %s and commit %s.\n' "$tag" "$version" "$head_commit"
if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
  printf 'version=%s\n' "$version" >> "$GITHUB_OUTPUT"
fi
