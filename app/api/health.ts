import { handleHealth } from "../server/routes.js";
// Hosted front end (deploy/vercel/): the same handler the Node server runs. It names no record, so
// it answers with app.viewers: required too, as on the Node server (viewer.ts, hostedRoute).
export const GET = handleHealth;
export const POST = handleHealth;
export const OPTIONS = handleHealth;
