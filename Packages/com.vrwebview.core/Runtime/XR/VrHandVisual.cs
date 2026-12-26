using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace VrWebView
{
    /// <summary>Shows a tracked hand as joint dots and reports the index finger tip pose.</summary>
    public class VrHandVisual : MonoBehaviour
    {
        static readonly List<XRHandSubsystem> Subsystems = new List<XRHandSubsystem>();

        readonly Transform[] _joints = new Transform[XRHandJointID.EndMarker.ToIndex()];

        public void Initialize(Transform trackingSpace, Material material)
        {
            transform.SetParent(trackingSpace, false);
            for (var i = 0; i < _joints.Length; i++)
            {
                var joint = new GameObject(XRHandJointIDUtility.FromIndex(i).ToString());
                joint.transform.SetParent(transform, false);
                joint.transform.localScale = Vector3.one * 0.012f;
                var dot = joint.AddComponent<SpriteRenderer>();
                dot.sharedMaterial = material;
                dot.sprite = VrDot.Sprite;
                dot.color = new Color(0.7f, 0.8f, 0.95f, 0.75f);
                dot.sortingOrder = 30000;
                _joints[i] = joint.transform;
            }
            SetVisible(false);
        }

        public void SetVisible(bool visible)
        {
            if (gameObject.activeSelf != visible) gameObject.SetActive(visible);
        }

        /// <summary>Updates the joints; returns false when the hand is not tracked.</summary>
        public bool UpdateJoints(bool left, out Pose indexTip)
        {
            indexTip = default;
            var subsystem = RunningSubsystem();
            if (subsystem == null) return false;

            var hand = left ? subsystem.leftHand : subsystem.rightHand;
            if (!hand.isTracked) return false;

            var head = Camera.main;
            for (var i = 0; i < _joints.Length; i++)
            {
                if (!hand.GetJoint(XRHandJointIDUtility.FromIndex(i)).TryGetPose(out var pose)) continue;
                _joints[i].localPosition = pose.position;
                if (head != null) _joints[i].rotation = head.transform.rotation; // Billboard.
            }

            return hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out indexTip);
        }

        static XRHandSubsystem RunningSubsystem()
        {
            SubsystemManager.GetSubsystems(Subsystems);
            foreach (var subsystem in Subsystems)
                if (subsystem.running)
                    return subsystem;
            return null;
        }
    }
}
