import { mkdtemp, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

/**
 * Minimal SYNTHETIC host enum catalog for tests.
 *
 * It is authored here and is NOT derived from ADOFAI, Unity or any game assembly.
 * It only covers the enums exercised by Studio/pack tests so they can run without a
 * local game installation or a real local catalog. Never ship this fixture as a real
 * host enum catalog; real catalogs are generated locally with tools/HostEnumCatalog
 * into a path outside the repository and are never committed or redistributed.
 */
export const HOST_ENUM_FIXTURE = {
  format: 'pev-host-enums-v1',
  source: {
    game: 'synthetic test fixture (not game-derived)',
    mode: 'test fixture authored in studio/tests/host-enums-fixture.ts',
    generator: 'studio/tests/host-enums-fixture.ts',
    assembliesScanned: 6,
    assembliesWithEnums: 6,
    enumCount: 8,
    memberCount: 28,
  },
  inputs: [],
  enums: {
    'DOTween:DG.Tweening.Ease': {
      name: 'Ease',
      members: { Unset: '0', Linear: '1', InSine: '2', OutSine: '3', InQuad: '5', OutQuad: '6', InOutQuad: '7' },
    },
    'UnityEngine.ParticleSystemModule:UnityEngine.ParticleSystemShapeMultiModeValue': {
      name: 'ParticleSystemShapeMultiModeValue',
      members: { Random: '0', Loop: '1', PingPong: '2', BurstSpread: '3' },
    },
    'Assembly-CSharp:DecPlacementType': {
      name: 'DecPlacementType',
      members: { Tile: '0', Path: '1' },
    },
    'Assembly-CSharp:LevelEventType': {
      name: 'LevelEventType',
      members: { SetSpeed: '0', Twirl: '1' },
    },
    'mscorlib:System.DayOfWeek': {
      name: 'DayOfWeek',
      members: { Sunday: '0', Monday: '1', Tuesday: '2', Wednesday: '3', Thursday: '4', Friday: '5', Saturday: '6' },
    },
    'System:System.Net.HttpStatusCode': {
      name: 'HttpStatusCode',
      members: { OK: '200', Processing: '102' },
    },
    'mscorlib:System.ExceptionResource': {
      name: 'ExceptionResource',
      members: { Arg_ArrayPlusOffTooSmall: '1', Arg_ArrayTypeMismatchException: '2' },
    },
    'System.Runtime:System.ExceptionResource': {
      name: 'ExceptionResource',
      members: { Arg_ArrayPlusOffTooSmall: '1', Arg_ArrayTypeMismatchException: '2' },
    },
  },
} as const

/** Write the synthetic fixture as host-enums.json inside an existing temporary directory. */
export async function writeHostEnumFixture(directory: string): Promise<string> {
  const path = join(directory, 'host-enums.json')
  await writeFile(path, JSON.stringify(HOST_ENUM_FIXTURE), 'utf8')
  return path
}

/**
 * Run a test body with PEV_HOST_ENUMS_PATH pointing at a fresh synthetic fixture in the
 * system temp directory, restoring the previous environment and deleting the fixture
 * afterward. Use this when the test spawns Studio's Python helpers (pack/unpack) or the
 * MCP server, which read the environment variable in their own processes.
 */
export async function withHostEnumFixture<T>(run: (hostEnumsPath: string) => Promise<T> | T): Promise<T> {
  const directory = await mkdtemp(join(tmpdir(), 'pev-enum-env-'))
  const previous = process.env.PEV_HOST_ENUMS_PATH
  try {
    const path = await writeHostEnumFixture(directory)
    process.env.PEV_HOST_ENUMS_PATH = path
    return await run(path)
  } finally {
    if (previous === undefined) delete process.env.PEV_HOST_ENUMS_PATH
    else process.env.PEV_HOST_ENUMS_PATH = previous
    await rm(directory, { recursive: true, force: true })
  }
}
