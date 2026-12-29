import QtQuick

Item {
    id: row
    required property int index
    required property var modelData
    required property var tones
    required property bool motion
    readonly property bool selectable: modelData.active && !modelData.divider
    readonly property bool highlighted: ListView.isCurrentItem || hover.hovered
    signal pick(int position)

    width: ListView.view.width
    height: modelData.divider ? 9 : 39
    enabled: selectable
    Accessible.role: Accessible.ListItem
    Accessible.name: modelData.title
    Accessible.ignored: modelData.divider
    Accessible.selected: modelData.marked
    Accessible.onPressAction: if (selectable) pick(index)

    Rectangle {
        anchors.centerIn: parent
        width: parent.width - (row.modelData.divider ? 18 : 0)
        height: row.modelData.divider ? 1 : parent.height - 2
        radius: 10
        color: row.modelData.divider ? row.tones.line :
               tap.pressed ? row.tones.pressed :
               row.highlighted ? row.tones.hover :
               row.modelData.marked ? row.tones.current : "transparent"
        Behavior on color {
            enabled: row.motion
            ColorAnimation { duration: 100; easing.type: Easing.OutCubic }
        }
    }
    Rectangle {
        id: swatch
        visible: row.modelData.swatch !== ""
        x: 12
        anchors.verticalCenter: parent.verticalCenter
        width: 18
        height: 18
        radius: 9
        color: row.modelData.swatch || "transparent"
        border.width: 2
        border.color: row.tones.card
        Accessible.ignored: true
    }
    Text {
        anchors.verticalCenter: parent.verticalCenter
        anchors.left: parent.left
        anchors.leftMargin: swatch.visible ? 41 : 13
        anchors.right: parent.right
        anchors.rightMargin: 34
        color: !row.selectable ? row.tones.dim : row.modelData.danger ? row.tones.danger :
               row.modelData.marked ? row.tones.accent : row.tones.ink
        font.pixelSize: 14
        font.family: "Inter"
        font.weight: row.modelData.marked ? Font.DemiBold : Font.Normal
        elide: Text.ElideRight
        textFormat: Text.PlainText
        text: row.modelData.title
        Accessible.ignored: true
    }
    Item {
        anchors.verticalCenter: parent.verticalCenter
        anchors.right: parent.right
        anchors.rightMargin: 13
        width: 14
        height: 14
        visible: row.modelData.marked
        Accessible.ignored: true

        // Two strokes avoid system font fallback for the check mark.
        Rectangle {
            x: 0
            y: 8
            width: 7
            height: 2
            radius: 1
            color: row.tones.accent
            rotation: 45
            antialiasing: true
        }
        Rectangle {
            x: 3
            y: 6
            width: 12
            height: 2
            radius: 1
            color: row.tones.accent
            rotation: -47
            antialiasing: true
        }
    }
    HoverHandler {
        id: hover
        acceptedDevices: PointerDevice.Mouse | PointerDevice.TouchPad | PointerDevice.Stylus
        onHoveredChanged: if (hovered) row.ListView.view.currentIndex = row.index
    }
    TapHandler {
        id: tap
        onTapped: row.pick(row.index)
    }
}
