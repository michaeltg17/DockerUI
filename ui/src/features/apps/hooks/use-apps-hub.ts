import {
  type HubConnection,
  HubConnectionBuilder,
  LogLevel,
} from '@microsoft/signalr';
import { useQueryClient } from '@tanstack/react-query';
import { useEffect } from 'react';

import type { App, LanScanSnapshot } from '../types';

import { APPS_QUERY_KEY } from './use-apps';
import { LAN_SCAN_QUERY_KEY } from './use-lan';

const APPS_UPDATED_EVENT = 'appsUpdated';

/** Carries the LAN scanner's stage, counts and findings, as the same shape the dialog reads. */
const LAN_SCAN_UPDATED_EVENT = 'lanScanUpdated';

/**
 * Subscribes to the SignalR hub and keeps the apps cache in sync
 * with whatever the Docker daemon is doing (including changes made
 * outside of this UI).
 */
export const useAppsHub = () => {
  const queryClient = useQueryClient();

  useEffect(() => {
    let connection: HubConnection | undefined;
    let isStopping = false;

    const start = async () => {
      const builder = new HubConnectionBuilder().withUrl('/api/apps/hub');

      // LogLevel.Error: the client's default logger writes its connection
      // trace/debug lines straight to the browser console, but real failures
      // (an unreachable hub) must still be visible there.
      connection = builder
        .withAutomaticReconnect()
        .configureLogging(LogLevel.Error)
        .build();

      connection.on(APPS_UPDATED_EVENT, (apps: App[]) => {
        queryClient.setQueryData(APPS_QUERY_KEY, apps);
      });

      // The scanner's own list: a scan outlives the dialog, so its progress and findings stream here
      // whether or not anyone is watching. Keeping the cache current is what lets the dialog show a
      // running scan's counts without asking for them.
      connection.on(LAN_SCAN_UPDATED_EVENT, (snapshot: LanScanSnapshot) => {
        queryClient.setQueryData(LAN_SCAN_QUERY_KEY, snapshot);
      });

      connection.onreconnected(() => {
        // The monitor only re-broadcasts on change, so fetch the
        // current state after the connection drops and recovers.
        void queryClient.invalidateQueries({ queryKey: APPS_QUERY_KEY });
        // A scan that finished (or was cancelled) while the connection was down told nobody.
        void queryClient.invalidateQueries({ queryKey: LAN_SCAN_QUERY_KEY });
      });

      try {
        await connection.start();
      } catch {
        // The API (or the Docker daemon) may be unreachable; the
        // apps query will surface the error to the user.
        if (!isStopping) {
          void queryClient.invalidateQueries({ queryKey: APPS_QUERY_KEY });
        }
      }
    };

    void start();

    return () => {
      isStopping = true;
      void connection?.stop();
    };
  }, [queryClient]);
};
