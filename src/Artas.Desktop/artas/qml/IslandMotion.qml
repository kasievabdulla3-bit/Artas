import QtQuick

// Use the presentation timestamp of the native transparent window. A fixed
// animation tick would quantize interrupted transitions on fast displays.
QtObject {
    id: parentMotion
    property real phase: 0
    property real demoPower: 0
    property real demoBeat: 0
    property bool audition: false
    property bool playing: false
    readonly property NumberAnimation clock: NumberAnimation {
        target: parentMotion
        property: "phase"
        from: 0
        to: 3600
        duration: 3600000
        loops: Animation.Infinite
        running: parentMotion.audition
    }

    onPhaseChanged: {
        if (audition && playing) {
            demoPower = 0.4 + 0.24 * Math.sin(phase * 9) + 0.16 * Math.cos(phase * 15)
            demoBeat = Math.exp(-8 * (phase % 0.6))
        }
    }

    function step(current: real, target: real, speed: real, dt: real): point {
        const rate = 32
        const gap = current - target
        const impulse = (speed + rate * gap) * dt
        const decay = Math.exp(-rate * dt)
        const distance = (gap + impulse) * decay
        const velocity = (speed - rate * impulse) * decay
        if (Math.abs(distance) < 0.15 && Math.abs(velocity) < 5)
            return Qt.point(target, 0)
        return Qt.point(target + distance, velocity)
    }

    function flakes(t: real, count: int, leaves: bool): var {
        const result = []
        for (let i = 0; i < count; ++i) {
            const wave = t * (0.8 + (i % 5) * 0.08) + i * 31
            const x = (1 + (i + 0.5) * 0.618034 + Math.cos(wave) * (leaves ? 0.036 : 0.016)) % 1
            const y = (i * 0.418 + t * (0.075 + (i % 5) * 0.022)) % 1
            result.push(x, y, 42 * Math.sin(wave) + i * 30, (0.48 + 0.5 * Math.sin(wave)) * Math.sin(Math.PI * y))
        }
        return result
    }

    function levels(t: real, volume: real, beat: real): var {
        const result = []
        for (let i = 0; i < 9; ++i) {
            const k = Math.abs(i - 4)
            const ripple = 0.52 + 0.27 * Math.sin(12*t - i) + 0.21 * Math.sin(6*t + i * 2.6)
            result.push(1.1 + (1 - 0.12*k) * Math.min(12, volume * (4 + 13*ripple) + beat * (5 + 2*Math.sin(i))))
        }
        return result
    }
}
