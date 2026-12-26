import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import {
  cancelLanScan,
  getLanScan,
  rescanLan,
  startLanScan,
  writeLanCards,
  type LanPortRange,
} from '../api/lan';

import { APPS_QUERY_KEY } from './use-apps';

/**
 * The one LAN scan this dashboard runs. The scan's own list lives server-side (a scan outlives the
 * dialog, a dashboard restart clears it), and the hub keeps this cache current while a scan runs - so
 * the dialog shows progress without polling for it.
 */
export const LAN_SCAN_QUERY_KEY = ['lan-scan'] as const;

export const useLanScan = () =>
  useQuery({ queryKey: LAN_SCAN_QUERY_KEY, queryFn: getLanScan });

export const useStartLanScan = () => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: ({
      subnet,
      ports,
    }: {
      subnet: string;
      ports: LanPortRange | null;
    }) => startLanScan(subnet, ports),
    onSuccess: (snapshot) => {
      queryClient.setQueryData(LAN_SCAN_QUERY_KEY, snapshot);
    },
  });
};

export const useCancelLanScan = () => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: cancelLanScan,
    onSuccess: (snapshot) => {
      queryClient.setQueryData(LAN_SCAN_QUERY_KEY, snapshot);
    },
  });
};

/**
 * Writes cards for the rows of a scan's list that were selected, seen or hidden. The server pushes the
 * fresh cards and the list without the rows it wrote, like any other card change; invalidating is only
 * what makes a dropped push impossible to miss.
 */
export const useWriteLanCards = () => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: ({ keys, hidden }: { keys: string[]; hidden: boolean }) =>
      writeLanCards(keys, hidden),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: APPS_QUERY_KEY });
      void queryClient.invalidateQueries({ queryKey: LAN_SCAN_QUERY_KEY });
    },
  });
};

export const useRescanLan = () => {
  const queryClient = useQueryClient();

  return useMutation({
    // Addressed by card key ('Lan:<host>:<port>'), like every other card operation.
    mutationFn: (appKey: string) => rescanLan(appKey),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: APPS_QUERY_KEY });
    },
  });
};
