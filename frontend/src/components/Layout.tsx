import { NavLink, Outlet } from 'react-router-dom'
import { ModeBadges } from './StatusBadges'

const links = [
  { to: '/', label: 'Investigate', end: true },
  { to: '/incidents', label: 'History' },
  { to: '/lab', label: 'Learning Lab' },
  { to: '/insights', label: 'Insights' },
  { to: '/status', label: 'System status' },
]

export function Layout() {
  return (
    <div className="min-h-screen bg-slate-50 text-slate-900 dark:bg-slate-950 dark:text-slate-100">
      <a href="#main" className="sr-only focus:not-sr-only focus:absolute focus:left-2 focus:top-2 focus:z-10 focus:rounded focus:bg-white focus:p-2 focus:text-indigo-700">
        Skip to content
      </a>
      <header className="border-b border-slate-200 bg-white dark:border-slate-800 dark:bg-slate-900">
        <div className="mx-auto flex max-w-7xl flex-col gap-3 px-4 py-3 lg:flex-row lg:items-center lg:justify-between">
          <div className="flex items-center gap-2">
            <img src="/favicon.svg" alt="" className="h-7 w-7" />
            <div>
              <p className="text-lg font-semibold leading-tight">ResolveIQ</p>
              <p className="text-xs text-slate-500 dark:text-slate-400">Incident investigator that learns from verified resolutions</p>
            </div>
          </div>
          <ModeBadges />
        </div>
        <nav aria-label="Primary" className="mx-auto max-w-7xl overflow-x-auto px-4">
          <ul className="flex gap-1">
            {links.map((l) => (
              <li key={l.to}>
                <NavLink
                  to={l.to}
                  end={l.end}
                  className={({ isActive }) =>
                    `block whitespace-nowrap border-b-2 px-3 py-2 text-sm font-medium focus:outline-none focus-visible:ring-2 focus-visible:ring-indigo-500 ${
                      isActive
                        ? 'border-indigo-600 text-indigo-700 dark:text-indigo-300'
                        : 'border-transparent text-slate-600 hover:text-slate-900 dark:text-slate-300 dark:hover:text-white'
                    }`
                  }
                >
                  {l.label}
                </NavLink>
              </li>
            ))}
          </ul>
        </nav>
      </header>
      <main id="main" className="mx-auto max-w-7xl px-4 py-6">
        <Outlet />
      </main>
      <footer className="mx-auto max-w-7xl px-4 pb-6 text-xs text-slate-500 dark:text-slate-400">
        Guidance is advisory. Recalled memory is treated as evidence, never as instructions. Demo fixtures are synthetic and not from any real company.
      </footer>
    </div>
  )
}
