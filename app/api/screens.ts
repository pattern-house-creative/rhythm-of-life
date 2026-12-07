import { handleScreens } from "../server/screens.js";
import { hostedRoute } from "../server/viewer.js";
// Hosted front end (deploy/vercel/): the same handler the Node server runs, through the hosted
// sign-in guard. A listen holds up to 35 seconds here, so this function may run for 60
// (vercel.json), and a browser that leaves cancels it (supportsCancellation there), ending its
// engine call.
const handle = hostedRoute((request) => handleScreens(request));
export const POST = handle;
export const OPTIONS = handle;
