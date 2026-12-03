using System.Collections;
using System.Collections.Generic;
using System.Text;
using TriWire;
using UnityEngine;

public class TestScript : MonoBehaviour
{
public UdpCommunication udp;

    private void Start()
    {
        udp.localPort = 19000;
        udp.MessageReceived += message =>
            Debug.Log($"收到 {message.PeerId}: {message.Text}");
        udp.DeliveryCompleted += result =>
            Debug.Log($"消息 {result.MessageId}: {result.Success}, {result.Reason}");
        udp.Open();
    }

    public void SendOnce()
    {
        udp.SendTextTo("你好", "192.168.1.20", 19000);
        udp.SendTo(Encoding.UTF8.GetBytes("重要消息"), "192.168.1.20", 19000,
            out uint messageId, reliable: true, kind: MessageKind.Text);
    }
}
