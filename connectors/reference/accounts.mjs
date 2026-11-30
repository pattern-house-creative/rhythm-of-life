// Prints the board's accounts and their keys, for the operator who connects them in Rhythm:
//
//   docker compose -p rhythm-connector-reference exec connector-reference node accounts.mjs
//
// The keys are secrets: paste one into Sources & settings, Connections, and nowhere else.
import { join } from "node:path";
import { loadAccounts } from "./board.mjs";

const accounts = loadAccounts(join(process.env.BOARD_DATA ?? "/data", "accounts.json"));
for (const account of accounts) console.log(`${account.id}\t${account.label ?? account.id}\t${account.key}`);
