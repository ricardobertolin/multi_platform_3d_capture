using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

/// <summary>
/// Draws the tracked hands as a glowing skeleton: a small dot on every joint and lines along the
/// fingers (wrist -> fingertips), for both hands. Toggle with "show hands" / "hide hands" or the
/// hand menu; hidden automatically while a photo is taken.
/// Uses MRTK's HandJointUtils, so it works with the OpenXR articulated hands of HoloLens 2.
/// </summary>
public class HandSkeleton : MonoBehaviour
{
    public Material material;
    public Color color = new Color(0.3f, 0.95f, 1f, 0.9f);
    public float jointSize = 0.008f;
    public float boneWidth = 0.0025f;

    public bool Visible { get; set; } = true;

    // finger chains, each starting at the wrist
    static readonly TrackedHandJoint[][] Chains =
    {
        new[] { TrackedHandJoint.Wrist, TrackedHandJoint.ThumbMetacarpalJoint, TrackedHandJoint.ThumbProximalJoint, TrackedHandJoint.ThumbDistalJoint, TrackedHandJoint.ThumbTip },
        new[] { TrackedHandJoint.Wrist, TrackedHandJoint.IndexMetacarpal, TrackedHandJoint.IndexKnuckle, TrackedHandJoint.IndexMiddleJoint, TrackedHandJoint.IndexDistalJoint, TrackedHandJoint.IndexTip },
        new[] { TrackedHandJoint.Wrist, TrackedHandJoint.MiddleMetacarpal, TrackedHandJoint.MiddleKnuckle, TrackedHandJoint.MiddleMiddleJoint, TrackedHandJoint.MiddleDistalJoint, TrackedHandJoint.MiddleTip },
        new[] { TrackedHandJoint.Wrist, TrackedHandJoint.RingMetacarpal, TrackedHandJoint.RingKnuckle, TrackedHandJoint.RingMiddleJoint, TrackedHandJoint.RingDistalJoint, TrackedHandJoint.RingTip },
        new[] { TrackedHandJoint.Wrist, TrackedHandJoint.PinkyMetacarpal, TrackedHandJoint.PinkyKnuckle, TrackedHandJoint.PinkyMiddleJoint, TrackedHandJoint.PinkyDistalJoint, TrackedHandJoint.PinkyTip },
        // across the knuckles (palm outline)
        new[] { TrackedHandJoint.IndexKnuckle, TrackedHandJoint.MiddleKnuckle, TrackedHandJoint.RingKnuckle, TrackedHandJoint.PinkyKnuckle },
    };

    class HandVisual
    {
        public Handedness handedness;
        public LineRenderer[] bones;
        public Transform[] joints; // one per TrackedHandJoint value
    }

    HandVisual left, right;

    void Start()
    {
        left = Build(Handedness.Left);
        right = Build(Handedness.Right);
    }

    HandVisual Build(Handedness h)
    {
        var root = new GameObject($"HandSkeleton {h}").transform;
        root.SetParent(transform, false);
        var v = new HandVisual { handedness = h, bones = new LineRenderer[Chains.Length] };
        for (int i = 0; i < Chains.Length; i++)
        {
            var go = new GameObject("bones");
            go.transform.SetParent(root, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = Chains[i].Length;
            lr.widthMultiplier = boneWidth;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (material != null) lr.sharedMaterial = material;
            lr.startColor = lr.endColor = color;
            v.bones[i] = lr;
        }
        int count = System.Enum.GetValues(typeof(TrackedHandJoint)).Length;
        v.joints = new Transform[count];
        for (int j = (int)TrackedHandJoint.Wrist; j < count; j++)
        {
            if ((TrackedHandJoint)j == TrackedHandJoint.Palm) continue;
            var s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(s.GetComponent<Collider>());
            s.transform.SetParent(root, false);
            s.transform.localScale = Vector3.one * jointSize;
            var r = s.GetComponent<Renderer>();
            if (material != null) r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            v.joints[j] = s.transform;
        }
        return v;
    }

    void LateUpdate()
    {
        UpdateHand(left);
        UpdateHand(right);
    }

    void UpdateHand(HandVisual v)
    {
        if (v == null) return;
        bool tracked = Visible && HandJointUtils.TryGetJointPose(TrackedHandJoint.Wrist, v.handedness, out _);
        for (int i = 0; i < v.bones.Length; i++)
        {
            var chain = Chains[i];
            bool ok = tracked;
            for (int k = 0; ok && k < chain.Length; k++)
            {
                ok = HandJointUtils.TryGetJointPose(chain[k], v.handedness, out var pose);
                if (ok) v.bones[i].SetPosition(k, pose.Position);
            }
            v.bones[i].enabled = ok;
        }
        for (int j = 0; j < v.joints.Length; j++)
        {
            if (v.joints[j] == null) continue;
            bool ok = false;
            if (tracked && HandJointUtils.TryGetJointPose((TrackedHandJoint)j, v.handedness, out var pose))
            {
                ok = true;
                v.joints[j].position = pose.Position;
            }
            if (v.joints[j].gameObject.activeSelf != ok) v.joints[j].gameObject.SetActive(ok);
        }
    }
}
