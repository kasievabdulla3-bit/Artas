import QtQuick

QtObject {
    id: feedback
    property bool motion: true
    property bool inside: false
    property bool held: false
    property real hover: inside ? 1 : 0
    property real pressure: held ? 1 : 0
    readonly property real factor: 1 - pressure * 0.03
    readonly property real tint: Math.min(1, hover * 0.5 + pressure * 0.5)

    Behavior on hover {
        enabled: feedback.motion
        NumberAnimation { duration: 125; easing.type: Easing.OutCubic }
    }
    Behavior on pressure {
        enabled: feedback.motion
        NumberAnimation {
            duration: feedback.held ? 100 : 150
            easing.type: Easing.BezierSpline
            easing.bezierCurve: [0.23, 1, 0.32, 1, 1, 1]
        }
    }
}
