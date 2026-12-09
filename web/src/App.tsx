import { Navigate, Route, Routes } from 'react-router-dom'
import { Layout } from './Layout'
import { NotFound } from './Cards'
import { Home } from './Home'
import { Results } from './Results'
import { PropertyDetailPage } from './PropertyDetail'
import { ApplyPage } from './ApplyPage'
import { SuburbIndex, SuburbPage } from './Suburb'
import { About, Admin, Privacy, Agents, Contact, StaffLogin } from './Pages'

export default function App() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<Home />} />
        <Route path="buy" element={<Results mode="buy" />} />
        <Route path="rent" element={<Results mode="rent" />} />
        <Route path="sold" element={<Results mode="sold" />} />
        <Route path="property/:id/:slug?" element={<PropertyDetailPage />} />
        <Route path="property/:id/apply" element={<ApplyPage />} />
<Route path="suburbs" element={<SuburbIndex />} />
        <Route path="suburb/:slug" element={<SuburbPage />} />
        <Route path="agents" element={<Agents />} />
        <Route path="selling" element={<Navigate to="/" replace />} />
        <Route path="resources" element={<Navigate to="/" replace />} />
        <Route path="about" element={<About />} />
<Route path="privacy" element={<Privacy />} />
        <Route path="contact" element={<Contact />} />
        <Route path="staff-login" element={<StaffLogin />} />
        <Route path="admin" element={<Admin />} />
        <Route path="*" element={<NotFound />} />
      </Route>
    </Routes>
  )
}
