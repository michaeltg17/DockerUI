import { type ClassValue, clsx } from 'clsx';
import { twMerge } from 'tailwind-merge';

export function cn(...inputs: ClassValue[]) {
  // The Tailwind lint reads the argument of clsx()/twMerge() as a class list, and here it is
  // a parameter, not a literal - there is nothing for it to check.
  // eslint-disable-next-line tailwindcss/no-custom-classname
  return twMerge(clsx(inputs));
}
