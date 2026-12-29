pragma ComponentBehavior: Bound
import QtQuick

Item {
    id: popup
    property var entries: []
    property var tones: ({})
    property bool motion: true
    property bool upwards: false
    property bool rightAligned: false
    property bool opened: false
    property alias current: options.currentIndex
    signal selected(int index)

    function locate(index: int): void {
        options.currentIndex = index
        options.positionViewAtIndex(index, ListView.Contain)
    }

    Rectangle {
        id: surface
        anchors.fill: parent
        anchors.margins: 5
        color: popup.tones.card || "transparent"
        border.color: popup.tones.line || "transparent"
        radius: 16
        transformOrigin: popup.upwards ? (popup.rightAligned ? Item.BottomRight : Item.BottomLeft)
                                     : (popup.rightAligned ? Item.TopRight : Item.TopLeft)
        scale: popup.opened ? 1 : 0.925
        opacity: popup.opened ? 1 : 0
        Behavior on scale {
            enabled: popup.motion
            NumberAnimation {
                duration: 180
                easing.type: Easing.BezierSpline
                easing.bezierCurve: [0.23, 1, 0.32, 1, 1, 1]
            }
        }
        Behavior on opacity {
            enabled: popup.motion
            NumberAnimation { duration: 150; easing.type: Easing.OutCubic }
        }
        ListView {
            id: options
            anchors.fill: parent
            anchors.margins: 7
            clip: true
            boundsBehavior: Flickable.StopAtBounds
            reuseItems: true
            highlightMoveDuration: 0
            keyNavigationEnabled: false
            Accessible.role: Accessible.List
            Accessible.name: qsTr("Варианты")
            model: popup.entries
            delegate: PickRow {
                tones: popup.tones
                motion: popup.motion
                onPick: position => popup.selected(position)
            }
        }
        Rectangle {
            visible: options.visibleArea.heightRatio < 1
            color: popup.tones.dim || "transparent"
            opacity: 0.65
            width: 3
            radius: 1.5
            height: options.visibleArea.heightRatio * options.height
            x: surface.width - 6
            y: 7 + options.visibleArea.yPosition * options.height
            Accessible.ignored: true
        }
    }
}
