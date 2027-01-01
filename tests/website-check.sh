#!/usr/bin/env bash
# Opens web/index.html in headless Chrome at the size of a PC and of a phone, and uses the list of tweaks.
# CHROME is the browser to use.
set -euo pipefail
cd "$(dirname "$0")/.."
page=$(mktemp -d)
trap 'rm -rf "$page"' EXIT

# First, so that an error in the scripts of the page is seen too.
{
  echo '<!doctype html><script>window.errors = []; addEventListener("error", e => errors.push(e.message));</script>'
  sed '/fonts\.g/d' web/index.html # the page waits for its fonts, so a slow connection would fail the check
  cat <<'HTML'
<script>
const failed = [...errors];
const check = (ok, what) => { if (!ok) failed.push(what); };
const shown = () => rows.filter(x => x.b.offsetParent).map(x => x.it.id);
const search = text => { $("find").value = text; $("find").dispatchEvent(new Event("input")); };
const tap = (id, block = "center") => { const b = rows.find(x => x.it.id === id).b; b.scrollIntoView({ block, behavior: "instant" }); b.click(); return b.getBoundingClientRect(); };
const phone = innerWidth <= 1040;

check(shown().length === allItems.length && allItems.length > 0, "not every tweak is listed");
check(document.querySelectorAll(".w-card").length === allItems.length, "not every tweak is in the demo");
check(document.documentElement.scrollWidth <= innerWidth, "the page is wider than the window");

for (const id of ["startads", "darkmode", "longpaths", "fileext"]) {
  const row = tap(id), detail = $("detail").getBoundingClientRect();
  check($("detail").textContent.includes(rows.find(x => x.it.id === id).it.desc), `${id}: wrong details`);
  check(row.top >= 0 && row.bottom <= innerHeight, `${id}: the tweak moved out of view`);
  check(detail.top < innerHeight && detail.bottom > 0, `${id}: the details are out of view`);
  check((detail.top >= row.bottom) === phone || !phone, `${id}: the details are not below the tweak`);
}

// At the lower edge of the window there is no room for the details, so the page has to scroll.
document.documentElement.style.scrollBehavior = "auto";
tap("powerplan", "end");
check($("detail").getBoundingClientRect().bottom <= innerHeight || !phone, "the details open below the window");

tap("compactview");
check($("detail").textContent.includes("Needs Windows 11"), "the needed version of Windows is missing");

search("  MENU   start ");
check(shown().includes("startads") && shown().length < 10, `menu start finds ${shown()}`);
check($("detail").textContent.includes("Start menu ads"), "the details are not of the tweak that was found");
search("AllowTelemetry");
check(shown().join() === "disableadid", `AllowTelemetry finds ${shown()}`);
search("nothing like this");
check(shown().length === 0 && $("none").textContent !== "" && !$("detail").offsetParent, "a search without results is not shown as one");
search("");
check(shown().length === allItems.length && $("none").textContent === "" && $("detail").offsetParent, "clearing the search does not bring everything back");

$("d-all").click();
check(selected.size > 0 && !allItems.some(i => i.interactive && !["disableadid", "startads", "classicroclick"].includes(i.id) && selected.has(i.id)), "Select all picks tools");
document.body.textContent = failed.length ? "FAILED: " + failed.join("; ") : `WEBSITE OK at ${innerWidth}`;
</script>
HTML
} > "$page/index.html"

for size in 1280,850 500,850; do
  result=$("${CHROME:-google-chrome}" --headless --no-sandbox --disable-gpu --window-size="$size" --user-data-dir="$page/$size" \
    --dump-dom "file://$page/index.html" 2>/dev/null | grep -oE '<body.*' || true)
  echo "$size: $result"
  [[ "$result" == *"WEBSITE OK"* ]] || exit 1
done
