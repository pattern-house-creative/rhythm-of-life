#!/bin/sh
# engine/shared-account-demo.sh: the shared AI account (docs/security.md, The shared AI account) over MCP, on a
# throwaway local stack with fictional people only. Starts a pgvector container on a random local port and the engine
# from this checkout on 127.0.0.1, makes Alex (a Family admin) and Sam, and a shared-account token; then, as an AI client
# would over /mcp: lists the tools (each takes `speaker`, naming the adults), saves a memory as Sam and one naming nobody
# (the owner, Alex), reads each as the other adult and as its own, and names someone who is not an adult. Everything is
# removed at the end, also when a step fails or the run is stopped. The token is kept in a temporary file and printed
# nowhere.
#
#   sh engine/shared-account-demo.sh
#
# Needs Docker, the .NET SDK, curl and Node; nothing else on the machine is touched. RHYTHM_DEMO_PORT picks the engine's
# local port (default 18181).
set -eu
here=$(cd "$(dirname "$0")" && pwd)
image=${RHYTHM_TEST_POSTGRES_IMAGE:-$(sed -n 's/.*\${RHYTHM_POSTGRES_IMAGE:-\([^}]*\)}.*/\1/p' "$here/../deploy/compose/engine.compose.yaml" | head -n 1)}
name=rhythm-shared-account-demo-$$
port=${RHYTHM_DEMO_PORT:-18181}
password=$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')
work=$(mktemp -d)
engine_pid=
cleanup() {
  if [ -n "$engine_pid" ]; then kill "$engine_pid" 2>/dev/null || true; wait "$engine_pid" 2>/dev/null || true; fi
  docker rm -f -v "$name" >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT
trap 'exit 130' INT TERM

say() { printf '\n== %s\n' "$*"; }

say "A throwaway database"
docker run -d --rm --name "$name" -e POSTGRES_PASSWORD="$password" -p "127.0.0.1::5432" "$image" >/dev/null
db_port=$(docker port "$name" 5432/tcp | head -n 1 | sed 's/.*://')
tries=0
until docker exec "$name" pg_isready -q -U postgres -h 127.0.0.1; do
  tries=$((tries + 1)); [ "$tries" -lt 60 ] || { echo "The database did not start." >&2; exit 1; }; sleep 1
done

# Two fictional adults, memory scopes and the memory tools on.
cat > "$work/rhythm.yaml" <<'EOF'
version: 1
instance: { name: Shared account demo }
timezone: Europe/London
people:
  - { id: alex, name: Alex }
  - { id: sam, name: Sam }
engine: { allowedHosts: [127.0.0.1] }
memory: { scopes: on, tools: on }
EOF
printf 'Host=127.0.0.1;Port=%s;Database=postgres;Username=postgres;Password=%s' "$db_port" "$password" > "$work/db"
od -An -N32 -tx1 /dev/urandom | tr -d ' \n' > "$work/app_token"
mkdir -p "$work/data"
export RHYTHM_CONFIG="$work/rhythm.yaml" RHYTHM_DB_FILE="$work/db" RHYTHM_ADMIN_DB_FILE="$work/db" \
  RHYTHM_APP_TOKEN_FILE="$work/app_token" RHYTHM_DATA="$work/data"

say "The engine, built from this checkout"
dotnet build "$here/src/Core" -v q -nologo >/dev/null
dll="$here/src/Core/bin/Debug/net10.0/Knowledge.dll"
rhythm() { dotnet "$dll" "$@"; }
rhythm migrate | tail -n 1
ASPNETCORE_URLS="http://127.0.0.1:$port" dotnet "$dll" serve > "$work/engine.log" 2>&1 &
engine_pid=$!
tries=0
until curl -fs "http://127.0.0.1:$port/health" >/dev/null 2>&1; do
  tries=$((tries + 1)); [ "$tries" -lt 90 ] || { echo "The engine did not start:" >&2; tail -n 20 "$work/engine.log" >&2; exit 1; }; sleep 1
done
echo "Engine up on 127.0.0.1:$port. Its first start put alex and sam in Family."
rhythm family admin alex
rhythm token create family-ai --shared-account --out "$work/token" | sed 's/[A-Za-z0-9_-]\{40,\}/<token>/g'
printf 'Authorization: Bearer %s\n' "$(cat "$work/token")" > "$work/auth"

# One JSON-RPC call to /mcp as the shared account; prints the answer's JSON (from an event stream or a plain body).
id=0
mcp() {
  id=$((id + 1))
  curl -s -X POST "http://127.0.0.1:$port/mcp" -H @"$work/auth" -H "Content-Type: application/json" \
    -H "Accept: application/json, text/event-stream" -w '\n%{http_code}\n' \
    --data "{\"jsonrpc\":\"2.0\",\"id\":$id,\"method\":\"$1\",\"params\":$2}" | sed 's/^data: //' | grep -v '^event:' | grep -v '^$'
}
# Reads an answer on stdin (its last line is the HTTP status) and prints what the step shows.
show() { node -e "const input = require(\"fs\").readFileSync(0, \"utf8\").trim(); $1"; }
call() { mcp tools/call "{\"name\":\"$1\",\"arguments\":$2}"; }

mcp initialize '{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"demo","version":"1"}}' >/dev/null

say "Every tool takes speaker: the household's adults, the owner first, and it says plainly what it is"
mcp tools/list '{}' | show '
const [body] = input.split("\n"); const tools = JSON.parse(body).result.tools;
const s = tools.find(t => t.name === "remember").inputSchema.properties.speaker;
console.log("tools:", tools.length, "| every one takes speaker:", tools.every(t => t.inputSchema.properties?.speaker));
console.log("speaker enum:", JSON.stringify(s.enum)); console.log("speaker says:", s.description);'

idOf='const [body] = input.split("\n"); const r = JSON.parse(body).result;
const text = r.content.map(c => c.text).join(" "); console.log(JSON.parse(text).id);'
textOf='const lines = input.split("\n"); const status = lines.pop(); const body = JSON.parse(lines.join("\n"));
const text = body.result ? body.result.content.map(c => c.text).join(" ") : JSON.stringify(body.error ?? body);
console.log("HTTP " + status + ": " + text.slice(0, 240));'

say "Saved as Sam (speaker sam), then with no speaker (the owner, Alex): each lands in that adult's own Private"
sams=$(call remember '{"content":"DEMO: sam'"'"'s library books are due on Friday.","speaker":"sam"}' | show "$idOf")
alexs=$(call remember '{"content":"DEMO: alex keeps the spare key under the blue pot."}' | show "$idOf")
echo "sam's memory $sams, alex's memory $alexs"
docker exec "$name" psql -U postgres -tA -c "SELECT id || ' is in ' || subject_id || '''s scope' FROM memories WHERE id IN ('$sams','$alexs')"

say "Read as Alex (the owner, no speaker): Sam's Private is not found"
call get "{\"id\":\"$sams\"}" | show "$textOf"
say "Read as Sam: found"
call get "{\"id\":\"$sams\",\"speaker\":\"sam\"}" | show "$textOf"
say "Alex's, read as Sam: not found; as Alex: found"
call get "{\"id\":\"$alexs\",\"speaker\":\"sam\"}" | show "$textOf"
call get "{\"id\":\"$alexs\",\"speaker\":\"alex\"}" | show "$textOf"

say "A speaker who is not an adult of this household is refused before any tool runs"
call get "{\"id\":\"$alexs\",\"speaker\":\"jo\"}" | show "$textOf"

say "The engine's log names the token and the adult each call acted for, never its arguments"
grep -i "acted\|speaker" "$work/engine.log" | tail -n 4 || echo "(nothing logged at this level)"

say "Done: the container, the engine and every file are removed now"
