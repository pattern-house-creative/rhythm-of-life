import { handleSources } from "../server/routes.js";
import { hostedRoute } from "../server/viewer.js";
// Hosted front end (deploy/vercel/): /api/status, /api/sync, /api/memories and /api/connections in one
// function, which vercel.json's rewrites send here, so the recipe stays within Vercel Hobby's twelve functions.
// The same handlers the Node server runs, each answering its own methods as before, through the hosted sign-in guard.
const handle = hostedRoute(handleSources);
export const GET = handle;
export const POST = handle;
export const OPTIONS = handle;
