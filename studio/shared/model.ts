export type Param = { name: string; type: string; default?: any; label?: any; [key: string]: any }
export type EventDef = { id: string; kind: 'action' | 'decoration'; params: Param[]; [key: string]: any }
export type Diagnostic = { code: string; severity: 'error' | 'warning'; path: string; message: string }
export type GraphNode = {
  id: string; type: string; x: number; y: number
  inputs: Record<string, number | string | { node: string }>
}
export type Graph = { nodes: GraphNode[] }
export type Project = {
  format: 1
  manifest: Record<string, any>
  graphs: Record<string, Graph>
  sources: Record<string, string>
  assets: string[]
  originalManifest?: { name: string; raw: string }
}

/** Keep the original single-event form on import, including unknown fields. */
export function eventsOf(project: Project): EventDef[] {
  const { manifest } = project
  return manifest.events?.length ? manifest.events : [manifest as EventDef]
}
export type Template = 'pulse' | 'shake' | 'spectrum' | 'blank' | 'showcase'
export type Snapshot = {
  name: string; revision: string; project: Project; diagnostics: Diagnostic[]
  undo: boolean; redo: boolean; author: string
}
