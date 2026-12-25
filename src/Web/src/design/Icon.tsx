const paths = {
  close: 'm6 6 12 12M18 6 6 18',
  remove: 'M4 7h16M9 7V4h6v3m-8 0 1 13h8l1-13m-7 4v5m4-5v5',
  secret: 'M7 11V8a5 5 0 0 1 10 0v3M5 11h14v9H5zm7 3v3',
  environments: 'm12 4 9 5-9 5-9-5zm-9 9.5 9 5 9-5',
} as const

/** A plain line icon for a button. The button itself carries the name. */
export function Icon({ name, size = 17 }: { name: keyof typeof paths; size?: number }) {
  return <svg aria-hidden="true" viewBox="0 0 24 24" width={size} height={size} fill="none" stroke="currentColor"
    strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round"><path d={paths[name]}/></svg>
}
