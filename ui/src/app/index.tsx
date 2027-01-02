import { useQueryClient } from '@tanstack/react-query';
import { useEffect } from 'react';

import { APPS_QUERY_KEY, getApps } from '@/features/apps';
import { LoginPage, useAuth } from '@/features/auth';

import { AppProvider } from './provider';
import { AppRouter } from './router';

// What the session check decides is who owns the panel below the top bar: the app list when the
// session is live, the login page when it is not. The shell is not part of that decision, because
// the top bar is the one part of the page a person expects to stay where it was across a refresh -
// gating it meant every reload took the search bar away for as long as the check took, then put
// everything back at once (#260). The apps request for that shell is started in the effect below
// anyway, so the shell is not a guess about the outcome, and a 401 from any request still ends the
// session and shows the login page. The panel has one loading state, not two: while the check is
// open it shows the same spinner the apps fetch shows, so a refresh never shows two spinners.
const AuthGate = () => {
  const state = useAuth((auth) => auth.state);
  const check = useAuth((auth) => auth.check);
  const queryClient = useQueryClient();

  useEffect(() => {
    void check();

    // Overlaps the boot's two requests: the session check is one trivial
    // round-trip, while the apps fetch is the real boot cost (a live daemon
    // query) and does not depend on the check's outcome, so boot drops from
    // check + fetch to the slower of the two. When signed out the prefetch
    // 401s, which is expected and harmless: the error leaves no data behind,
    // so the query is stale and the dashboard's own useApps refetches on
    // mount once signed in.
    void queryClient.prefetchQuery({
      queryKey: APPS_QUERY_KEY,
      queryFn: getApps,
    });
  }, [check, queryClient]);

  if (state === 'signed-out') {
    return <LoginPage />;
  }

  return <AppRouter />;
};

export const App = () => {
  return (
    <AppProvider>
      <AuthGate />
    </AppProvider>
  );
};
