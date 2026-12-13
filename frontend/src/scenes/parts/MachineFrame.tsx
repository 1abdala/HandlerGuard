import { Html } from '@react-three/drei'
import { ARM_BEAM_Y, type Layout, toSceneX } from '../layout'
import { Box, Cyl, PALETTE } from './primitives'

/** Static structure: base, deck, posts, gantry beam and station labels. */
export function MachineFrame({ layout }: { layout: Layout }) {
  const posts: Array<[number, number]> = [
    [-4.45, -1.45],
    [-4.45, 1.45],
    [4.45, -1.45],
    [4.45, 1.45],
  ]
  const stations: Array<{ x: number; label: string }> = [
    { x: toSceneX(layout.trayX), label: 'INPUT TRAY' },
    { x: toSceneX(layout.stageX), label: 'POSITIONING + VISION' },
    { x: toSceneX(layout.socketX), label: 'TEST SOCKET' },
    { x: toSceneX(layout.gateX), label: 'SORT / OUTPUT' },
  ]
  return (
    <group>
      {/* Base cabinet and deck plate (deck top = y 0). */}
      <Box p={[0, -0.45, 0]} s={[9.6, 0.9, 3.9]} c={PALETTE.base} metal={0.2} rough={0.75} />
      <Box p={[0, -0.02, 0]} s={[9.2, 0.04, 3.5]} c={PALETTE.deck} metal={0.3} rough={0.55} />
      <Box p={[0, -0.9, 0]} s={[9.8, 0.08, 4.1]} c="#0d1218" />
      {/* Station floor markings. */}
      {stations.map((s) => (
        <Box
          key={s.label}
          p={[s.x, 0.003, 1.28]}
          s={[1.5, 0.006, 0.06]}
          c={PALETTE.accent}
          metal={0}
          rough={0.9}
        />
      ))}
      {/* Safety frame. */}
      {posts.map(([x, z]) => (
        <Box key={`${x}${z}`} p={[x, 1.1, z]} s={[0.2, 2.2, 0.2]} c={PALETTE.frame} />
      ))}
      <Box p={[0, ARM_BEAM_Y, 0]} s={[9.0, 0.22, 0.34]} c={PALETTE.steel} metal={0.7} rough={0.35} />
      <Box p={[0, ARM_BEAM_Y + 0.17, -1.45]} s={[9.0, 0.12, 0.12]} c={PALETTE.frame} />
      <Box p={[0, ARM_BEAM_Y + 0.17, 1.45]} s={[9.0, 0.12, 0.12]} c={PALETTE.frame} />
      <Box p={[-4.45, ARM_BEAM_Y + 0.17, 0]} s={[0.12, 0.12, 2.9]} c={PALETTE.frame} />
      <Box p={[4.45, ARM_BEAM_Y + 0.17, 0]} s={[0.12, 0.12, 2.9]} c={PALETTE.frame} />
      <Box p={[-4.45, ARM_BEAM_Y - 0.08, 0]} s={[0.14, 0.14, 1.5]} c={PALETTE.steelDark} />
      <Box p={[4.45, ARM_BEAM_Y - 0.08, 0]} s={[0.14, 0.14, 1.5]} c={PALETTE.steelDark} />
      {/* Beam rail highlight. */}
      <Box p={[0, ARM_BEAM_Y - 0.13, 0]} s={[9.0, 0.03, 0.12]} c={PALETTE.accent} metal={0.2} rough={0.5} />
      {/* Beacon tower. */}
      <Cyl p={[4.45, 2.45, -1.45]} r={0.06} h={0.5} c="#444c56" />
      {stations.map((s) => (
        <Html
          key={s.label}
          position={[s.x, 0.02, 1.5]}
          center
          distanceFactor={11}
          style={{ pointerEvents: 'none' }}
        >
          <div className="scene-label">{s.label}</div>
        </Html>
      ))}
    </group>
  )
}
