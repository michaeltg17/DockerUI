import { http } from '@/lib/api-client';

/** How the dashboard authenticates: a password is required, or it is open. */
export type AuthMode = 'password' | 'open';

/** Which file supplied the credential. Never the credential itself. */
export type CredentialSource = 'passwordFile' | 'hashFile';

/**
 * What the dashboard will say about its own credential: the file it was read
 * from and the work factor a sign-in is checked with. Enough to confirm a
 * deployment is wired as intended, and no secret.
 */
export type AuthCredential = {
  path: string;
  algorithm: string;
  memorySizeKiB: number;
  iterations: number;
  parallelism: number;
};

/**
 * The auth endpoints' answer: the mode, and in password mode which input the
 * credential came from.
 */
export type AuthStatus = {
  mode: AuthMode;
  source: CredentialSource | null;
  credential: AuthCredential | null;
};

/**
 * The current session's state. Answers 401 while a password is required and no
 * valid session exists, so the login page can tell the two modes apart.
 */
export const getAuthStatus = () => http.get<AuthStatus>('/auth/me');

/** Signs in with the dashboard's password; an incorrect one rejects. */
export const login = (password: string) =>
  http.post<AuthStatus>('/auth/login', { password });
