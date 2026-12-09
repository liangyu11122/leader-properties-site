// Starts a throw-away API for the browser tests: its own port, its own temp data folder, a temp copy of the sample feed,
// pickup-only mail and no external calls. It never touches the dev API (:5274) or the real data folder.
import { spawn, spawnSync } from 'node:child_process'
import { cpSync, existsSync, mkdirSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const here = dirname(fileURLToPath(import.meta.url))
const repo = resolve(here, '..', '..')
const project = join(repo, 'src', 'PropertySite.Api')
const port = process.env.E2E_API_PORT ?? '5290'
const root = join(tmpdir(), 'propertysite-e2e')

rmSync(root, { recursive: true, force: true })
mkdirSync(root, { recursive: true })

if (!process.env.E2E_SKIP_BUILD) {
  const b = spawnSync('dotnet', ['build', project, '-c', 'Debug', '-v', 'q', '--nologo'], { stdio: 'inherit', shell: false })
  if (b.status !== 0) process.exit(b.status ?? 1)
}

// run from a copy so rebuilding the project never fights a running test server
cpSync(join(project, 'bin', 'Debug', 'net10.0'), join(root, 'api'), { recursive: true })
cpSync(join(repo, 'sample-feed'), join(root, 'feed'), { recursive: true, preserveTimestamps: true })
mkdirSync(join(root, 'data'), { recursive: true })
// offline school data (if it was imported on this machine) so the schools block can be exercised without any download
const schools = join(project, 'App_Data', 'schools.db')
if (existsSync(schools)) cpSync(schools, join(root, 'data', 'schools.db'))

const env = {
  ...process.env,
  ASPNETCORE_URLS: `http://localhost:${port}`,
  ASPNETCORE_ENVIRONMENT: 'Testing',
  Storage__DataPath: join(root, 'data'),
  Feed__Source: 'Local',
  Feed__Local__Path: join(root, 'feed'),
  Sync__MinFileAgeSeconds: '0',
  Sync__InitialDelaySeconds: '1',
  Sync__DownloadRemoteImages: 'false',
  Admin__Username: 'admin',
  Admin__Password: 'zx7-kestrel-9271-quartz',
  Admin__PasswordHash: '',
  Admin__ApiKey: '',
  Admin__SharedLoginAlongsideAccounts: 'true',
  Mail__Mode: 'Pickup',
  Mail__OutboxPath: join(root, 'outbox'),
  Mail__RedirectAllTo: '',
  Geocoding__Enabled: 'false',
  Nearby__Enabled: 'false',
  Applications__PerIpPerHour: '1000',
  Feed__Sftp__Password: '',
}

const child = spawn('dotnet', [join(root, 'api', 'PropertySite.Api.dll')], { env, cwd: join(root, 'api'), stdio: 'inherit' })
const stop = () => { child.kill() }
process.on('SIGTERM', stop)
process.on('SIGINT', stop)
process.on('exit', stop)
child.on('exit', (code) => process.exit(code ?? 0))
