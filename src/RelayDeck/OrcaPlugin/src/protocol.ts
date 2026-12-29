export type Limit = { name: string; left: number; resets: string | null; common: boolean }
export type Account = { id: string; name: string; left: number | null; limits: Limit[]; checked: string | null }
export type Session = { id: string; title: string; account: string | null }
export type View = { next: string; auto: string | null; accounts: Account[]; sessions: Session[]; autoSwitch: boolean; error: string | null }

declare module 'orca' {
  interface PluginRequests {
    'accounts.get': { output: View }
    'accounts.choose': { input: { next: string }; output: View }
    'accounts.autoSwitch': { input: { on: boolean }; output: View }
  }
}
