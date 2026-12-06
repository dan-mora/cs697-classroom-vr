using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// Shares the whiteboard's drawing between all players in a session.
//
// Put this on the Whiteboard, next to a Network Object component.
//
// How it works:
// - Only the player who owns a marker or the eraser (whoever is holding it)
//   draws with it. Their strokes are drawn on their own board straight away
//   and collected during the frame.
// - Once per frame, the collected strokes are sent to everyone else, who draw
//   them on their boards.
// - Every player keeps a list of all strokes so far. When someone joins late,
//   they ask the board's owner for that list and replay it, so they see what
//   was drawn before they arrived.
[RequireComponent(typeof(Whiteboard))]
public class NetworkWhiteboard : NetworkBehaviour
{
    // One stroke: a round-ended line between two points on the board.
    // Points are texture coordinates (0-1), so they mean the same on every device.
    public struct Stroke : INetworkSerializeByMemcpy
    {
        public Vector2 from;
        public Vector2 to;
        public float radius;   // in pixels of the board's texture
        public Color32 color;
    }

    [Tooltip("How many strokes go in one message when catching up a late joiner.")]
    public int historyChunkSize = 150;

    Whiteboard board;
    readonly List<Stroke> history = new List<Stroke>();
    readonly List<Stroke> outgoing = new List<Stroke>();

    // A late joiner holds on to live strokes until the history has arrived,
    // so older strokes are never drawn on top of newer ones.
    bool waitingForHistory;
    bool receivedFirstChunk;
    readonly List<Stroke> heldWhileWaiting = new List<Stroke>();

    void Awake()
    {
        board = GetComponent<Whiteboard>();
    }

    public override void OnNetworkSpawn()
    {
        if (IsOwner)
        {
            // We're the first one here (or we own the board), so our board is
            // already the true state.
            waitingForHistory = false;
        }
        else
        {
            waitingForHistory = true;
            receivedFirstChunk = false;
            heldWhileWaiting.Clear();
            RequestHistoryRpc();
        }
    }

    // If the board's owner leaves before sending us the history and the board
    // is handed to us, stop waiting and use what we have.
    public override void OnGainedOwnership()
    {
        if (waitingForHistory) FinishCatchingUp();
    }

    // Called by the Whiteboard for strokes made on this device.
    public void SubmitLocalStroke(Vector2 from, Vector2 to, float radius, Color color)
    {
        var stroke = new Stroke { from = from, to = to, radius = radius, color = color };
        Apply(stroke);
        history.Add(stroke);
        outgoing.Add(stroke);
    }

    // Send this frame's strokes in one go.
    void LateUpdate()
    {
        if (!IsSpawned || outgoing.Count == 0) return;

        for (int i = 0; i < outgoing.Count; i += historyChunkSize)
        {
            int count = Mathf.Min(historyChunkSize, outgoing.Count - i);
            StrokesRpc(outgoing.GetRange(i, count).ToArray());
        }
        outgoing.Clear();
    }

    // Live strokes from another player.
    [Rpc(SendTo.NotMe)]
    void StrokesRpc(Stroke[] strokes)
    {
        foreach (Stroke s in strokes)
        {
            if (waitingForHistory)
            {
                heldWhileWaiting.Add(s);
            }
            else
            {
                Apply(s);
                history.Add(s);
            }
        }
    }

    // A late joiner asks the board's owner for everything drawn so far.
    [Rpc(SendTo.Owner)]
    void RequestHistoryRpc(RpcParams rpcParams = default)
    {
        ulong requester = rpcParams.Receive.SenderClientId;

        if (history.Count == 0)
        {
            HistoryChunkRpc(new Stroke[0], true, RpcTarget.Single(requester, RpcTargetUse.Temp));
            return;
        }

        for (int i = 0; i < history.Count; i += historyChunkSize)
        {
            int count = Mathf.Min(historyChunkSize, history.Count - i);
            bool last = i + count >= history.Count;
            HistoryChunkRpc(history.GetRange(i, count).ToArray(), last,
                RpcTarget.Single(requester, RpcTargetUse.Temp));
        }
    }

    // The owner's reply, in pieces.
    [Rpc(SendTo.SpecifiedInParams)]
    void HistoryChunkRpc(Stroke[] strokes, bool last, RpcParams rpcParams = default)
    {
        if (!waitingForHistory) return;

        // Start from a blank board, so anything drawn before joining is replaced
        // by the session's real drawing.
        if (!receivedFirstChunk)
        {
            receivedFirstChunk = true;
            board.Clear();
            history.Clear();
        }

        foreach (Stroke s in strokes)
        {
            Apply(s);
            history.Add(s);
        }

        if (last) FinishCatchingUp();
    }

    void FinishCatchingUp()
    {
        waitingForHistory = false;
        foreach (Stroke s in heldWhileWaiting)
        {
            Apply(s);
            history.Add(s);
        }
        heldWhileWaiting.Clear();
    }

    void Apply(Stroke s)
    {
        board.ApplyStroke(s.from, s.to, s.radius, s.color);
    }
}
