#!/bin/sh
# cli/family-levels-demo.sh: the three levels (docs/dev/family-accounts.md section 7) shown through an MCP client, in a
# throwaway Docker stack with two fictional adults, Alex and Sam, and fictional text only.
#
#   this checkout's images -> init (no input, no demo data) -> memory.scopes, memory.tools and memory.share on -> up ->
#   a token for Alex, one for Sam and one for the household -> the tool list names make_private and
#   share_with_household -> Alex's new dashboard is hers alone -> Share with Household of version 1: Sam lists it and
#   reads that version, as Alex -> a version 2 waits for Alex's confirm: Sam still reads 1 -> Make private: Sam may not,
#   Alex may, and Sam no longer lists it -> Alex's memory is hers, shared with the Household and made private again ->
#   a Household memory nobody wrote, made Sam's own (Make it mine): Alex no longer lists it -> down -v
#
#   RHYTHM_MODEL_DIR=<folder with the pinned MiniLM files> \
#   COMPOSE_PROJECT_NAME=rhythm-levels RHYTHM_VERSION=levels RHYTHM_APP_PORT=18480 RHYTHM_MCP_PORT=18581 \
#   sh cli/family-levels-demo.sh
#
# The last four are the defaults. Like cli/lifecycle.sh it runs only in a checkout with no install (no
# deploy/compose/rhythm.yaml, .env or secrets/), in a Compose project of its own, under an image tag and on ports no
# other stack uses; it builds this checkout's engine and app images and pulls nothing, the engine reads the model from
# RHYTHM_MODEL_DIR (cli/e2e.compose.yaml), and it removes what it made, volumes included. It prints each step and what
# the engine answered, and stops at the first answer that is not the one the levels promise.
set -eu
cd "$(dirname "$0")/.."
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME-rhythm-levels}" RHYTHM_VERSION="${RHYTHM_VERSION:-levels}" MSYS_NO_PATHCONV=1
app=${RHYTHM_APP_PORT:-18480}
mcp=${RHYTHM_MCP_PORT:-18581}
unset RHYTHM_APP_PORT RHYTHM_MCP_PORT # init writes them into .env
deploy=deploy/compose
secrets=$deploy/secrets
refuse() { echo "cli/family-levels-demo.sh: $*" >&2; exit 2; }
case "$(printf %s "$COMPOSE_PROJECT_NAME" | tr 'A-Z' 'a-z')" in
  "" | rhythm) refuse "the Compose project '$COMPOSE_PROJECT_NAME' is empty or an install's default (rhythm): give the run its own (COMPOSE_PROJECT_NAME)." ;;
esac
if [ -e $deploy/rhythm.yaml ] || [ -e $deploy/.env ] || [ -e $secrets ]; then
  refuse "an install exists in $deploy; run this in a checkout without one."
fi
model=${RHYTHM_MODEL_DIR:-}
if [ -z "$model" ] || [ ! -f "$model/model_quantized.onnx" ] || [ ! -f "$model/vocab.txt" ]; then
  refuse "NOT RUN: set RHYTHM_MODEL_DIR to a folder holding the pinned MiniLM files (model_quantized.onnx, vocab.txt)."
fi
command -v curl >/dev/null 2>&1 || refuse "needs curl."
command -v node >/dev/null 2>&1 || refuse "needs Node.js to read MCP responses."
label="label=com.docker.compose.project=$COMPOSE_PROJECT_NAME"
made=$(docker ps -aq --filter "$label") && volumes=$(docker volume ls -q --filter "$label") || refuse "Docker does not answer."
[ -z "$made$volumes" ] ||
  refuse "the Compose project $COMPOSE_PROJECT_NAME already has containers or volumes: give the run its own (COMPOSE_PROJECT_NAME)."
for image in rhythm-engine rhythm-app; do
  [ -z "$(docker ps -aq --filter "ancestor=$image:$RHYTHM_VERSION" 2>/dev/null)" ] ||
    refuse "another stack's containers run $image:$RHYTHM_VERSION, which the run builds: give it its own tag (RHYTHM_VERSION)."
  if built=$(docker image inspect -f '{{index .Config.Labels "com.docker.compose.project"}}' "$image:$RHYTHM_VERSION" 2>/dev/null); then
    [ "$built" = "$COMPOSE_PROJECT_NAME" ] ||
      refuse "$image:$RHYTHM_VERSION is already here, built by ${built:-no Compose project}, not by $COMPOSE_PROJECT_NAME: give the run its own tag (RHYTHM_VERSION)."
  fi
done
for port in "$app" "$mcp"; do
  answered=0
  curl -s -o /dev/null --max-time 2 "http://127.0.0.1:$port/" || answered=$?
  [ "$answered" = 7 ] || refuse "something already answers on 127.0.0.1:$port: choose free ports (RHYTHM_APP_PORT, RHYTHM_MCP_PORT)."
done
RHYTHM_E2E_MODEL_DIR=$(cd "$model" && { pwd -W 2>/dev/null || pwd; })
export RHYTHM_E2E_MODEL_DIR COMPOSE_PATH_SEPARATOR=: COMPOSE_FILE=compose.yaml:../../cli/e2e.compose.yaml

dc() { (cd $deploy && docker compose -p "$COMPOSE_PROJECT_NAME" "$@"); }
cleanup() {
  # The files belong to the services' users, so they are removed from inside a container.
  dc --profile cli run --rm --no-deps --entrypoint rm cli -rf /work/rhythm.yaml /work/.env /work/secrets /work/data >/dev/null 2>&1 || true
  dc --profile cli down -v --remove-orphans >/dev/null 2>&1 || true
}
trap cleanup EXIT
step() { printf '\n== %s\n' "$1"; }
fail() { echo "FAILED: $*" >&2; exit 1; }
said() { printf '   %s\n' "$(printf %s "$1" | cut -c1-240)"; }
mcp() { # <token file> <JSON-RPC body>
  curl -s -X POST "http://127.0.0.1:$mcp/mcp" -H "Authorization: Bearer $(cat "$1")" -H 'Content-Type: application/json' \
    -H 'Accept: application/json, text/event-stream' -H 'MCP-Protocol-Version: 2025-03-26' -d "$2"
}
# The engine may return JSON as structured content or as text inside an MCP event stream.
call() {
  raw=$(mcp "$1" "{\"jsonrpc\":\"2.0\",\"id\":\"t\",\"method\":\"tools/call\",\"params\":{\"name\":\"$2\",\"arguments\":$3}}") || return 1
  printf '%s' "$raw" | node -e '
    const input = require("node:fs").readFileSync(0, "utf8").trim();
    const data = input.split(/\r?\n/).filter(line => line.startsWith("data:")).map(line => line.slice(5).trimStart());
    const {result, error} = JSON.parse(data.length ? data.join("\n") : input);
    if (!result || error) throw new Error("No MCP result");
    const content = result.structuredContent ?? result.content?.find(block => block.type === "text")?.text;
    if (content == null || (result.isError && process.argv[1] !== "refusal")) {
      console.error(typeof content === "string" ? content : "Tool call failed");
      process.exit(1);
    }
    if (typeof content === "string") {
      try { console.log(JSON.stringify(JSON.parse(content))); }
      catch { console.log(content); }
    } else console.log(JSON.stringify(content));
  ' "${4:-success}"
}
result_id() { node -e 'const id = JSON.parse(require("node:fs").readFileSync(0, "utf8")).id; if (!id) process.exit(1); console.log(id)'; }
# A failed list call is never evidence that an item is hidden.
absent() {
  listing=$(call "$1" "$2" "$3") || fail "could not read $2"
  if printf '%s' "$listing" | grep -Fq "$4"; then fail "$5"; fi
}
feeds='[{"name":"agents","kind":"sessions","star":null}]'

step "this checkout's images, a throwaway install for two fictional adults, memory scopes, tools and share on"
dc build engine app >/dev/null 2>&1 || fail "could not build the engine and app images from this checkout"
out=$(./rhythm init --no-input --starter no --people "Alex, Sam" --timezone Europe/London --demo no --app-port "$app" --mcp-port "$mcp" 2>&1) ||
  fail "init: $out"
# rhythm.yaml belongs to the services' users, so it is changed from inside a container, as cli/journeys.sh does.
dc --profile cli run --rm --no-deps --entrypoint sed cli -i -e 's/^  scopes: off /  scopes: on  /' \
  -e '/^memory:/a\  share: on' -e '/^memory:/a\  tools: on' /work/rhythm.yaml >/dev/null 2>&1 || fail "could not switch the levels on"
grep -q '^  scopes: on ' $deploy/rhythm.yaml && grep -A3 '^memory:' $deploy/rhythm.yaml | grep -q '^  share: on$' &&
  grep -A3 '^memory:' $deploy/rhythm.yaml | grep -q '^  tools: on$' || fail "rhythm.yaml does not say memory scopes, tools and share on"
./rhythm up >/dev/null 2>&1 || fail "up"
{ ./rhythm token create levels-alex --person alex && ./rhythm token create levels-sam --person sam &&
  ./rhythm token create levels-household; } >/dev/null 2>&1 || fail "token create"
alex=$secrets/harness_levels-alex_token sam=$secrets/harness_levels-sam_token household=$secrets/harness_levels-household_token

step "the tool list names make_private and share_with_household (only with memory scopes on)"
listed=$(mcp "$alex" '{"jsonrpc":"2.0","id":"l","method":"tools/list"}')
for tool in make_private share_with_household; do
  echo "$listed" | grep -q "\"name\":\"$tool\"" || fail "$tool is not listed"
  said "listed: $tool"
done

step "Alex's new dashboard lands in her Private: Sam does not list it"
out=$(call "$alex" save_dashboard "{\"note\":\"First version.\",\"title\":\"DEMO garden plan\",\"html\":\"<p>DEMO garden plan</p>\",\"feeds\":$feeds}")
said "$out"
board=$(echo "$out" | result_id)
[ -n "$board" ] || fail "no dashboard id: $out"
absent "$sam" list_dashboards '{}' "$board" "Sam lists Alex's Private dashboard"
said "Sam's list does not name $board"

step "Share with Household of version 1: Sam lists it and reads that version, as Alex"
out=$(call "$alex" share_with_household "{\"kind\":\"dashboard\",\"id\":\"$board\",\"version\":1}"); said "$out"
echo "$out" | grep -q '"how":"shared"' || fail "not shared: $out"
call "$sam" list_dashboards '{}' | grep -q "$board" || fail "Sam does not list the shared dashboard"
out=$(call "$sam" list_dashboards "{\"dashboardId\":\"$board\"}"); said "$out"
echo "$out" | grep -q '"readAs":"owner"' || fail "Sam's read is not through the share: $out"

step "a version 2 waits for Alex's confirm: Sam still reads version 1"
call "$alex" save_dashboard "{\"note\":\"Second version.\",\"dashboardId\":\"$board\",\"title\":\"DEMO garden plan, v2\",\"html\":\"<p>DEMO v2</p>\",\"feeds\":$feeds}" >/dev/null
absent "$sam" list_dashboards "{\"dashboardId\":\"$board\"}" 'DEMO garden plan, v2' "Sam reads version 2 before Alex shares it"
said "Sam still reads: DEMO garden plan"
out=$(call "$alex" share_with_household "{\"kind\":\"dashboard\",\"id\":\"$board\",\"version\":2}"); said "$out"
call "$sam" list_dashboards "{\"dashboardId\":\"$board\"}" | grep -q 'DEMO garden plan, v2' || fail "Sam does not read version 2 once confirmed"

step "Make private: Sam may not take it private; once Alex does, Sam no longer lists it"
out=$(call "$sam" make_private "{\"kind\":\"dashboard\",\"id\":\"$board\"}" refusal); said "$out"
echo "$out" | grep -q 'names no dashboard you read' || fail "Sam took Alex's dashboard private"
out=$(call "$alex" make_private "{\"kind\":\"dashboard\",\"id\":\"$board\"}"); said "$out"
echo "$out" | grep -q '"how":"unshared"' || fail "not taken back: $out"
absent "$sam" list_dashboards '{}' "$board" "Sam still lists it"
said "Sam's list does not name $board"

step "Alex's memory is hers; shared with the Household, Sam lists it; made private, Sam does not"
out=$(call "$alex" remember '{"content":"DEMO: the fictional quince tree needs pruning in February."}'); said "$out"
note=$(echo "$out" | result_id)
[ -n "$note" ] || fail "no memory id: $out"
absent "$sam" list_recent '{}' "$note" "Sam lists Alex's Private memory"
out=$(call "$alex" share_with_household "{\"kind\":\"memory\",\"id\":\"$note\"}"); said "$out"
echo "$out" | grep -q '"scope":"shared"' || fail "the memory was not shared: $out"
call "$sam" list_recent '{}' | grep -q "$note" || fail "Sam does not list the shared memory"
out=$(call "$alex" make_private "{\"kind\":\"memory\",\"id\":\"$note\"}"); said "$out"
absent "$sam" list_recent '{}' "$note" "Sam still lists it"
said "Sam's list does not name $note"

step "a Household memory nobody wrote, made Sam's own (Make it mine): Alex no longer lists it"
out=$(call "$household" remember '{"content":"DEMO: the fictional bins go out on Tuesday.","workspace":"shared"}'); said "$out"
bins=$(echo "$out" | result_id)
[ -n "$bins" ] || fail "no memory id: $out"
call "$alex" list_recent '{}' | grep -q "$bins" || fail "Alex does not list the Household memory"
out=$(call "$sam" make_private "{\"kind\":\"memory\",\"id\":\"$bins\"}"); said "$out"
echo "$out" | grep -q '"madeMine":true' || fail "not made Sam's: $out"
absent "$alex" list_recent '{}' "$bins" "Alex still lists it"
said "Alex's list does not name $bins"

step "done: every step answered as the levels promise; the stack is removed"
