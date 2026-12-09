// Waits for the throw-away API to finish its first sync (including the 100-photo stress listing) so every spec starts with the sample data loaded.
export default async function globalSetup() {
  const deadline = Date.now() + 180_000
  let last = ''
  while (Date.now() < deadline) {
    try {
      const list = (await (await fetch('http://localhost:5290/api/properties?pageSize=100')).json()) as { total: number; items: { id: number }[] }
      let max = 0
      for (const p of list.items) {
        const d = (await (await fetch(`http://localhost:5290/api/properties/${p.id}`)).json()) as { images?: string[] }
        max = Math.max(max, d.images?.length ?? 0)
      }
      last = `total=${list.total} maxImages=${max}`
      if (list.total >= 10 && max >= 50) return
    } catch (e) { last = String(e) }
    await new Promise((r) => setTimeout(r, 1500))
  }
  throw new Error(`Test API did not finish its first sync in time (${last})`)
}
