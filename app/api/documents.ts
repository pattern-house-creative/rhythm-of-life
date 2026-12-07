import { handleDocuments } from "../server/documents.js";
import { hostedRoute } from "../server/viewer.js";
// Hosted front end (deploy/vercel/): the same handler the Node server runs, through the hosted
// sign-in guard. A hosted platform may cap request bodies below the 5 MiB a document may have; its
// own limit applies there.
const handle = hostedRoute((request) => handleDocuments(request));
export const GET = handle;
export const POST = handle;
export const OPTIONS = handle;
