#!/usr/bin/env bash
# Collects the licenses of a Go program: its own, and those of every module compiled into it.
# The program itself lists its modules. A list in go.mod format replaces that for a program that doesn't.
set -euo pipefail
output=${1:?Usage: go-licenses.sh <folder> <program> <module@version of the program> [file in that module that lists its modules]}
program=$2
main=$3
list=${4:-}
extra=$(dirname "$0")/licenses
# A module can require a newer Go than the one in the image.
export GOTOOLCHAIN=auto

# Prints the folder with the source code of a module.
download() {
  local result
  result=$(cd /tmp && go mod download -json "$1") || { echo "$result" >&2; return 1; }
  sed -n 's/^\t"Dir": "\(.*\)",$/\1/p' <<< "$result"
}

mkdir -p "$output"
cp "$(go env GOROOT)/LICENSE" "$output/GO-LICENSE"
main_folder=$(download "$main")
if [[ -n $list ]]; then
  modules=$(awk '/^(require )?\t?[^ \/]+\.[^ ]+ v[0-9]/ { sub(/^require /, ""); print $1 "@" $2 }' "$main_folder/$list")
else
  # A replacement from the program's own repository has no version. The module that it replaces has the same license.
  modules=$(go version -m "$program" | awk -F '\t' '
    $2 == "dep" { if (module) print module; module = $3 "@" $4 }
    $2 == "=>" && $4 != "(devel)" { module = $3 "@" $4 }
    END { if (module) print module }')
fi
[[ -n $modules ]] || { echo "$program doesn't list its modules. Give a file that does."; exit 1; }

# Together is much faster than one by one below.
(cd /tmp && go mod download "$main" $modules)
echo "$(basename "$program") can contain these modules. Each address leads to the source code. The first is the program itself, whose repository also has its changes to other modules. The licenses are in the folders next to this file." > "$output/SOURCES.txt"
for module in "$main" $modules; do
  folder=$(download "$module")
  mapfile -d '' files < <(cd "$folder" && find . -type f -regextype posix-extended \
    -iregex '.*/([^/]*[-_ ])?(un)?(licen[cs]es?|copying|copyright|notices?|patents|credits)([-_. ][^/]*)?|.*/licenses/[^/]*' \
    -not -iname '*.go' -not -path '*/testdata/*' -print0)
  mkdir -p "$output/$module"
  [[ ${#files[@]} -eq 0 ]] || (cd "$folder" && cp --parents --no-preserve=mode "${files[@]}" "$output/$module/")
  # Some modules only refer to their license. Its text is then in this repository.
  [[ ! -d $extra/${module%@*} ]] || cp "$extra/${module%@*}"/* "$output/$module/"

  mapfile -d '' own < <(find "$output/$module" -maxdepth 1 -type f -iregex '.*/[^/]*\(licen[cs]e\|copying\)[^/]*' -print0)
  [[ ${#own[@]} -gt 0 ]] || { echo "$module, which is part of $program, has no license. Find it, and add it to deploy/azure/licenses if Packboat may publish it."; exit 1; }
  if head -qn 15 "${own[@]}" | grep -iE 'GENERAL PUBLIC LICENSE|Business Source License|Server Side Public License|Elastic License|Commons Clause'; then
    echo "$module, which is part of $program, has a license with more conditions than Packboat is prepared for."; exit 1
  fi
  echo "https://pkg.go.dev/$module" >> "$output/SOURCES.txt"
done
