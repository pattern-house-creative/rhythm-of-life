import { ShareList } from "./ShareList";
import { ShareView } from "./ShareView";
import { TopBar } from "./TopBar";

const shareAt =
  /^\/s\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/?$/;

// The guest page (docs/dev/sharing.md): at the share address's root, the guest's shares; at
// /s/<share id>, that share. Each is its own page load; nothing here moves between them.
export function GuestApp({ path = location.pathname }: { path?: string }) {
  const share = shareAt.exec(path);
  if (share) return <ShareView key={share[1]} id={share[1]} />;
  if (path === "/") return <ShareList />;
  return (
    <div className="guest">
      <TopBar title="Shared with you" />
      <main className="guest-main">
        <div className="guest-note">
          <p>There is nothing at this address.</p>
          <p>
            <a href="/">Your shares</a>
          </p>
        </div>
      </main>
    </div>
  );
}
