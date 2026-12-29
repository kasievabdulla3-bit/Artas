import QtQuick

// A single reversible channel. Widgets present its value without a second clock.
QtObject {
    id: channel
    property real value: 0
    property int duration: 180
    readonly property bool moving: animation.running
    signal settled()

    readonly property NumberAnimation animation: NumberAnimation {
        target: channel
        property: "value"
        duration: channel.duration
        easing.type: Easing.BezierSpline
        easing.bezierCurve: [0.23, 1, 0.32, 1, 1, 1]
        onFinished: channel.settled()
    }

    function seek(position: real): void {
        animation.stop()
        value = position
    }

    function travel(destination: real, milliseconds: int): void {
        animation.stop()
        if (milliseconds <= 0 || Math.abs(destination - value) < 0.001) {
            value = destination
            settled()
            return
        }
        duration = milliseconds
        animation.from = value
        animation.to = destination
        animation.start()
    }
}
