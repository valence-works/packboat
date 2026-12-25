import type { WorkspaceLocation } from './navigation'

// A page with unsaved work sets this to hear about menu clicks first and ask what to do.
export const leaving:{ask?:(next:WorkspaceLocation)=>void} = {}
