import { handleInsights } from "../server/insights.js";
import { hostedRoute } from "../server/viewer.js";
// Hosted front end (deploy/vercel/): the same handler the Node server runs, through the hosted sign-in guard.
const handle = hostedRoute((request) => handleInsights(request));
export const GET = handle;
export const POST = handle;
export const OPTIONS = handle;
