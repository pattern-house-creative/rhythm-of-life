// A view's code, fetched ahead of its first use, then handed to React.lazy at
// once. React's lazy takes a thenable that calls back before it returns and
// renders the view in place. Handed the module's own promise instead, the view
// suspends on its first render, shows its fallback and waits for React's 300 ms
// reveal throttle: most of a tap's time to the explorer on a full sky
// (docs/dev/performance.md). Until it is fetched, or when fetching failed, `now`
// loads it as lazy always did.
export function fetchedAhead<T>(load: () => Promise<T>) {
  let code: T | undefined;
  const fetch = () =>
    load().then((m) => {
      code = m;
      return m;
    });
  const now = (): Promise<T> =>
    code === undefined
      ? fetch()
      : ({
          then: (done: (m: T) => void) => done(code!),
        } as PromiseLike<T> as Promise<T>);
  return { fetch, now };
}
