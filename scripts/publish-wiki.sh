#!/usr/bin/env bash
# Publishes docs/wiki to the GitHub wiki of the repository.
#
#   scripts/publish-wiki.sh                 # clones the wiki into a temporary folder
#   scripts/publish-wiki.sh path/to/clone   # uses an existing clone of the wiki
#   WIKI_REMOTE=git@github.com:me/fork.wiki.git scripts/publish-wiki.sh
#
# The pages are copied, their links are rewritten for GitHub (Page.md -> Page), a _Sidebar.md is built from
# docs/wiki/toc.yml, and the change is committed. The diff is shown and nothing is pushed until you answer yes.
# GitHub creates the wiki repository only when its first page is saved in the web interface, so do that once first.

set -euo pipefail

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
source_dir="$repo_root/docs/wiki"
remote="${WIKI_REMOTE:-git@github.com:tiglate/libaibell.wiki.git}"

if [[ $# -gt 0 ]]; then
    wiki_dir="$1"
    [[ -d "$wiki_dir/.git" ]] || { echo "$wiki_dir is not a git clone." >&2; exit 1; }
    git -C "$wiki_dir" pull --ff-only
else
    wiki_dir="$(mktemp -d)"
    trap 'rm -rf -- "$wiki_dir"' EXIT
    if ! git clone --quiet "$remote" "$wiki_dir"; then
        echo "Could not clone $remote. Create the first wiki page in the GitHub web interface, then run this again." >&2
        exit 1
    fi
fi

# Pages: every Markdown file except partials (_*.md); links to sibling pages lose their .md extension.
for page in "$source_dir"/*.md; do
    name="$(basename -- "$page")"
    [[ "$name" == _* ]] && continue
    sed -E 's/\]\(([A-Za-z0-9_-]+)\.md(#[^)]*)?\)/](\1\2)/g' "$page" > "$wiki_dir/$name"
done

# Sidebar from toc.yml: a top-level entry is a bold link or a group heading; the group's items are a list.
awk '
    function link(name, href) { sub(/\.md$/, "", href); return "[" name "](" href ")" }
    /^- name:/     { name = substr($0, index($0, ":") + 2); next }
    /^  href:/     { print "**" link(name, substr($0, index($0, ":") + 2)) "**"; next }
    /^  items:/    { print "\n**" name "**\n"; next }
    /^    - name:/ { item = substr($0, index($0, ":") + 2); next }
    /^      href:/ { print "- " link(item, substr($0, index($0, ":") + 2)) }
' "$source_dir/toc.yml" > "$wiki_dir/_Sidebar.md"

cd "$wiki_dir"
git add --all
if git diff --cached --quiet; then
    echo "The wiki is already up to date."
    exit 0
fi

git --no-pager diff --cached --stat
read -r -p "Show the full diff? [y/N] " show
[[ "$show" =~ ^[Yy]$ ]] && git --no-pager diff --cached

read -r -p "Commit and push these changes to $remote? [y/N] " answer
if [[ ! "$answer" =~ ^[Yy]$ ]]; then
    echo "Nothing pushed."
    exit 0
fi
git commit --quiet -m "Update the wiki from docs/wiki"
git push --quiet
echo "Wiki published."
