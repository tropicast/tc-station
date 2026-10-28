#!/usr/bin/env bash
# Tests scripts/mirror-release.sh (#102) with stand-ins for gh and aws: a release's assets in a local
# folder, a bucket in another. Runs the mirror without and with STORE_PRODUCT_ID and checks what the bucket
# and manifest.json hold. Needs bash, git, python3, coreutils.
#
#   bash tests/scripts/mirror-release.test.sh
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failures=0
check() {
  if eval "$2"; then echo "ok   - $1"; else echo "FAIL - $1"; failures=$((failures + 1)); fi
}

# A git checkout with the tag, holding the install script and guide the mirror takes from it.
repo="$work/repo"
mkdir -p "$repo/scripts" "$repo/docs/install"
echo 'Write-Output install' > "$repo/scripts/install-windows-msix.ps1"
echo '# Install' > "$repo/docs/install/README.md"
git -C "$repo" init -q -b main
git -C "$repo" -c user.email=t@t -c user.name=t add -A
git -C "$repo" -c user.email=t@t -c user.name=t commit -q -m init
git -C "$repo" tag v1.2.3
mkdir -p "$repo/.git/refs/remotes/origin" && git -C "$repo" update-ref refs/remotes/origin/main HEAD
cp "$root/scripts/mirror-release.sh" "$repo/scripts/mirror-release.sh"

# The release's assets.
release="$work/release"
mkdir -p "$release"
for name in Tropicast-Station-1.2.3-win-x64.msix Tropicast-Station-1.2.3-win-x64-store.msix \
  Tropicast-Station-1.2.3-osx-arm64.dmg Tropicast-Station-1.2.3-osx-x64.dmg \
  Tropicast-Station-1.2.3-x86_64.AppImage tropicast.cer; do
  echo "$name" > "$release/$name"
done
(cd "$release" && sha256sum -- * > SHA256SUMS.txt)

# gh: the release is published, not a pre-release; download copies the assets.
bin="$work/bin"
mkdir -p "$bin"
cat > "$bin/gh" <<SH
#!/usr/bin/env bash
case "\$1 \$2" in
  "release view") if [[ "\$*" == *isDraft* ]]; then echo "false false"; else echo v1.2.3; fi ;;
  "release download") dir="\${@: -1}"; cp "$release"/* "\$dir"/ ;;
  *) echo "gh stand-in: unexpected \$*" >&2; exit 1 ;;
esac
SH
# aws: s3 cp / rm and s3api head-object / list-objects-v2 on a folder.
bucket="$work/bucket"
cat > "$bin/aws" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
args=("$@")
[[ ${args[0]} == --endpoint-url ]] && args=("${args[@]:2}")
key_of() { local url=$1; echo "${url#s3://*/}"; }
value() { local name=$1; shift; while (($#)); do [[ $1 == "$name" ]] && { echo "$2"; return; }; shift; done; }
case "${args[0]} ${args[1]}" in
  "s3 cp") src="${args[-2]}"; key="$(key_of "${args[-1]}")"; mkdir -p "$(dirname "$BUCKET_DIR/$key")"; cp "$src" "$BUCKET_DIR/$key" ;;
  "s3 rm") rm -f "$BUCKET_DIR/$(key_of "${args[-1]}")" ;;
  "s3api head-object") stat -c %s "$BUCKET_DIR/$(value --key "${args[@]}")" ;;
  "s3api list-objects-v2") prefix="$(value --prefix "${args[@]}")"
    (cd "$BUCKET_DIR" && find . -type f -path "./$prefix*" | sed 's#^\./##' | paste -sd '\t') ;;
  *) echo "aws stand-in: unexpected ${args[*]}" >&2; exit 1 ;;
esac
SH
chmod +x "$bin/gh" "$bin/aws"

mirror() {
  rm -rf "$bucket" && mkdir -p "$bucket/releases/tc-station/latest"
  # An earlier version's files, which the mirror must delete.
  for old in Tropicast-Station-1.2.2-win-x64.msix install-windows-msix.ps1 tropicast.cer; do
    echo old > "$bucket/releases/tc-station/latest/$old"
  done
  if ! PATH="$bin:$PATH" BUCKET_DIR="$bucket" STORAGE_S3_ENDPOINT=http://s3.test STORAGE_S3_BUCKET=b \
    AWS_ACCESS_KEY_ID=k AWS_SECRET_ACCESS_KEY=s GH_REPO=tropicast/tc-station "$@" \
    bash "$repo/scripts/mirror-release.sh" v1.2.3 > "$work/log" 2>&1; then
    [[ ${EXPECT_FAILURE:-} ]] || { echo "mirror failed:"; cat "$work/log"; }
    return 1
  fi
}
latest="$bucket/releases/tc-station/latest"
has() { [[ -f "$latest/$1" ]]; }
manifest() { python3 -c "import json,sys; m=json.load(open('$latest/manifest.json')); print($1)"; }

echo "# Without STORE_PRODUCT_ID"
mirror env
check "mirror succeeds" "true"
check "direct MSIX mirrored" "has Tropicast-Station-1.2.3-win-x64.msix"
check "certificate and install script mirrored" "has tropicast.cer && has install-windows-msix.ps1"
check "Store package not mirrored" "! has Tropicast-Station-1.2.3-win-x64-store.msix"
check "previous version deleted" "! has Tropicast-Station-1.2.2-win-x64.msix"
check "manifest: win-x64 is the MSIX file" \
  "[[ \$(manifest \"[f.get('name') for f in m['files'] if f['platform']=='win-x64']\") == \"['Tropicast-Station-1.2.3-win-x64.msix']\" ]]"
check "manifest: no store entry" "[[ \$(manifest \"any('store' in f for f in m['files'])\") == False ]]"

echo "# With STORE_PRODUCT_ID"
mirror env STORE_PRODUCT_ID=9NBLGGH4R315
check "mirror succeeds" "true"
check "no MSIX, certificate or install script" \
  "! has Tropicast-Station-1.2.3-win-x64.msix && ! has tropicast.cer && ! has install-windows-msix.ps1"
check "Store package not mirrored" "! has Tropicast-Station-1.2.3-win-x64-store.msix"
check "macOS and Linux kept" "has Tropicast-Station-1.2.3-osx-arm64.dmg && has Tropicast-Station-1.2.3-x86_64.AppImage"
check "manifest: win-x64 points to the Store" \
  "[[ \$(manifest \"[f for f in m['files'] if f['platform']=='win-x64']\") == \"[{'platform': 'win-x64', 'store': 'https://apps.microsoft.com/detail/9NBLGGH4R315', 'productId': '9NBLGGH4R315'}]\" ]]"
check "manifest: no certificate or script entry" \
  "[[ \$(manifest \"sorted({f['platform'] for f in m['files']})\") == \"['checksums', 'linux-x64', 'osx-arm64', 'osx-x64', 'readme', 'win-x64']\" ]]"

echo "# With a malformed STORE_PRODUCT_ID"
if EXPECT_FAILURE=1 mirror env STORE_PRODUCT_ID='9N../evil'; then
  check "refused" "false"
else
  check "refused" "grep -q '12-character' \"$work/log\""
fi

if ((failures)); then
  echo "$failures failed"; echo "--- last log:"; cat "$work/log"; exit 1
fi
echo "all passed"
