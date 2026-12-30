#!/usr/bin/env bash
#
# Offers the manifest in packaging/winget/manifest/ to microsoft/winget-pkgs as a pull request, for
# a package they do not have yet. .github/workflows/winget.yml runs it after update.sh.
#
#   GH_TOKEN=... packaging/winget/submit.sh 2.6.40
#
# The files go on a branch of the token owner's fork, made from the fork's master as it stands. The
# fork is not brought up to date first, and does not have to be: the submission only adds a folder
# of its own. Bringing it up to date needs a token with the workflow scope as soon as winget-pkgs
# has changed one of its own workflows, and GitHub refuses it with a 422 without that.
#
# GitHub answers now and then with an error that has nothing in it, so every call is tried a few
# times, and says which one it is and what came back. Each looks first whether it has been done
# already, since a call that failed on the way back may have worked.
#
# With a pull request for the package open already, nothing is sent and that is not a failure: a
# second one beside it is not what a moderator wants to find.

set -euo pipefail

VERSION="${1:?which version, for example 2.6.40}"
DIR="$(cd "$(dirname "$0")" && pwd)/manifest"
PACKAGE="PetervdPas.JingleBox2"
UPSTREAM="microsoft/winget-pkgs"
BRANCH="$PACKAGE-$VERSION"
TARGET="manifests/p/PetervdPas/JingleBox2/$VERSION"
TITLE="New package: $PACKAGE version $VERSION"
PAUSE="${PAUSE:-5}"

# Runs a call until it works, five times at the most. What it is called comes first.
attempt() {
  local what="$1" n said
  shift
  for n in 1 2 3 4 5; do
    if said="$("$@" 2>&1)"; then
      printf '%s' "$said"
      return 0
    fi
    echo "$what, attempt $n: $(printf '%s' "$said" | tr '\r\n' '  ' | cut -c1-400)" >&2
    if [ "$n" -lt 5 ]; then sleep $((n * PAUSE)); fi
  done
  echo "::error title=Not sent to winget::GitHub refused five times: $what" >&2
  return 1
}

# A call that changes something, its status line kept so a refusal with no words still says a number.
change() { gh api -i "$@"; }

owner() { gh api user --jq .login | grep .; }

open_request() {
  gh pr list -R "$UPSTREAM" --author "$OWNER" --state open --limit 100 --json title,url \
    --jq "[.[] | select(.title | contains(\"$PACKAGE\"))][0].url // \"none\"" | grep .
}

master() { gh api "repos/$FORK/git/ref/heads/master" --jq .object.sha | grep .; }

has_branch() { gh api "repos/$FORK/git/ref/heads/$BRANCH" > /dev/null 2>&1; }

no_branch() {
  has_branch || return 0
  change -X DELETE "repos/$FORK/git/refs/heads/$BRANCH"
}

branch() {
  has_branch || change -X POST "repos/$FORK/git/refs" -f ref="refs/heads/$BRANCH" -f sha="$BASE"
}

file() {
  gh api "repos/$FORK/contents/$TARGET/$2?ref=$BRANCH" > /dev/null 2>&1 ||
    change -X PUT "repos/$FORK/contents/$TARGET/$2" -f message="$TITLE" -f branch="$BRANCH" \
      -f content="$(tr -d '\r' < "$1" | base64 -w0)"
}

request() {
  local there
  there="$(open_request)" || return 1
  if [ "$there" != "none" ]; then echo "$there"; return 0; fi
  gh pr create -R "$UPSTREAM" --base master --head "$OWNER:$BRANCH" --title "$TITLE" \
    --body "New package $PACKAGE, version $VERSION, from https://github.com/petervdpas/JingleBox2/releases/tag/v$VERSION"
}

OWNER="$(attempt "asking whose token this is" owner)"
FORK="$OWNER/winget-pkgs"

OPEN="$(attempt "looking for an open pull request" open_request)"
if [ "$OPEN" != "none" ]; then
  echo "::notice title=Not sent to winget::$OPEN is still waiting for a moderator, so $VERSION was not sent beside it"
  exit 0
fi

BASE="$(attempt "reading the fork's master" master)"

attempt "clearing an old branch $BRANCH" no_branch > /dev/null
attempt "making the branch $BRANCH" branch > /dev/null
echo "made $BRANCH on $FORK"

for f in "$DIR"/*.yaml; do
  name="$(basename "$f")"
  attempt "adding $name" file "$f" "$name" > /dev/null
  echo "added $TARGET/$name"
done

URL="$(attempt "opening the pull request" request)"
echo "::notice title=Sent to winget::$(printf "%s" "$URL" | tail -1)"
