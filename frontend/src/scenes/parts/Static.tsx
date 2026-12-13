import { useEffect, useMemo } from 'react'
import { mat, type MatKey } from '../assets'
import { Builder } from '../build'

/** Materials that must not cast shadows (the wire mesh and glass would shadow like solid sheets). */
const NO_SHADOW: ReadonlySet<MatKey> = new Set<MatKey>(['mesh', 'glass'])

/**
 * Renders static geometry described by `build`, merged into one mesh per material. `build` must be a stable
 * reference (module-level function or memoised); the merged geometries are disposed on unmount.
 * Decorative parts are not click targets, so a guard or housing never steals a click from the part behind it.
 */
export function Static({ build, pickable = false }: { build: (b: Builder) => void; pickable?: boolean }) {
  const geos = useMemo(() => {
    const b = new Builder()
    build(b)
    return b.finish()
  }, [build])
  useEffect(() => () => geos.forEach(([, g]) => g.dispose()), [geos])
  return (
    <>
      {geos.map(([key, g]) => (
        <mesh
          key={key}
          geometry={g}
          material={mat(key)}
          castShadow={!NO_SHADOW.has(key)}
          receiveShadow={key !== 'mesh' && key !== 'glass'}
          raycast={pickable ? undefined : () => null}
          renderOrder={NO_SHADOW.has(key) ? 3 : 0}
        />
      ))}
    </>
  )
}
