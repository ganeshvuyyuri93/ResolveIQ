import { Link, Route, Routes } from 'react-router-dom'
import { Layout } from './components/Layout'
import { EmptyState } from './components/ui'
import { HistoryPage } from './pages/HistoryPage'
import { IncidentPage } from './pages/IncidentPage'
import { InsightsPage } from './pages/InsightsPage'
import { InvestigatePage } from './pages/InvestigatePage'
import { LabPage } from './pages/LabPage'
import { StatusPage } from './pages/StatusPage'

export default function App() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<InvestigatePage />} />
        <Route path="incidents" element={<HistoryPage />} />
        <Route path="incidents/:id" element={<IncidentPage />} />
        <Route path="lab" element={<LabPage />} />
        <Route path="insights" element={<InsightsPage />} />
        <Route path="status" element={<StatusPage />} />
        <Route
          path="*"
          element={
            <EmptyState title="Page not found">
              <Link to="/" className="underline">
                Back to Investigate
              </Link>
            </EmptyState>
          }
        />
      </Route>
    </Routes>
  )
}
