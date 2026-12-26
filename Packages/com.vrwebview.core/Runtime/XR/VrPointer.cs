using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace VrWebView
{
    /// <summary>
    /// Input for one side of the body: a controller or a tracked hand drives a UI ray (trigger or pinch to
    /// click and drag, thumbstick to scroll), and a tracked index finger can also poke the UI directly.
    /// </summary>
    [DefaultExecutionOrder(-200)] // Before the EventSystem reads the interactors.
    public class VrPointer : MonoBehaviour
    {
        const float PressThreshold = 0.65f;
        const float ReleaseThreshold = 0.4f;
        const float StickDeadZone = 0.15f;
        const float ScrollNotchesPerSecond = 12f;

        bool _left;
        bool _handTracking;
        bool _pressed;
        XRRayInteractor _ray;
        XRPokeInteractor _poke;
        VrPointerVisual _visual;
        VrHandVisual _hand;

        struct Sample
        {
            public Vector3 position;
            public Quaternion rotation;
            public bool pressed;
            public Vector2 scroll;
            public bool isController;
        }

        /// <param name="trackingSpace">The XR Origin camera offset; all device poses are local to it.</param>
        public void Initialize(Transform trackingSpace, bool left, bool handTracking, Material material)
        {
            _left = left;
            _handTracking = handTracking;
            transform.SetParent(trackingSpace, false);

            var rayObject = new GameObject("Ray");
            rayObject.SetActive(false);
            rayObject.transform.SetParent(transform, false);
            _ray = rayObject.AddComponent<XRRayInteractor>();
            _ray.handedness = left ? InteractorHandedness.Left : InteractorHandedness.Right;
            _ray.enableUIInteraction = true;
            _ray.manipulateAttachTransform = false;
            _ray.maxRaycastDistance = 10f;
            _ray.selectInput.inputSourceMode = XRInputButtonReader.InputSourceMode.Unused;
            _ray.activateInput.inputSourceMode = XRInputButtonReader.InputSourceMode.Unused;
            _ray.uiPressInput.inputSourceMode = XRInputButtonReader.InputSourceMode.ManualValue;
            _ray.uiScrollInput.inputSourceMode = XRInputValueReader.InputSourceMode.ManualValue;
            _visual = rayObject.AddComponent<VrPointerVisual>();
            _visual.Initialize(_ray, material);

            if (!handTracking) return;

            var pokeObject = new GameObject("Poke");
            pokeObject.SetActive(false);
            pokeObject.transform.SetParent(transform, false);
            _poke = pokeObject.AddComponent<XRPokeInteractor>();
            _poke.handedness = left ? InteractorHandedness.Left : InteractorHandedness.Right;
            _poke.enableUIInteraction = true;

            _hand = new GameObject("Hand Visual").AddComponent<VrHandVisual>();
            _hand.Initialize(trackingSpace, material);
        }

        void Update()
        {
            var hasSample = TryReadController(out var sample) || (_handTracking && TryReadAimHand(out sample));
            var isController = hasSample && sample.isController;

            var poking = false;
            if (_handTracking)
            {
                var tipPose = default(Pose);
                var tracked = !isController && _hand.UpdateJoints(_left, out tipPose);
                _hand.SetVisible(tracked);
                if (tracked)
                {
                    _poke.transform.SetLocalPositionAndRotation(tipPose.position, tipPose.rotation);
                    poking = IsNearCanvas(_poke.transform.position);
                }
                SetActive(_poke.gameObject, tracked && poking);
            }

            // A finger close to a panel pokes it; the ray is turned off to avoid clicking twice.
            if (!hasSample || poking)
            {
                _pressed = false;
                _ray.uiPressInput.manualPerformed = false;
                SetActive(_ray.gameObject, false);
                return;
            }

            _pressed = sample.pressed;
            _ray.transform.SetLocalPositionAndRotation(sample.position, sample.rotation);
            _ray.uiPressInput.manualPerformed = _pressed;
            _ray.uiPressInput.manualValue = _pressed ? 1f : 0f;
            _ray.uiScrollInput.manualValue = sample.scroll * (ScrollNotchesPerSecond * Time.unscaledDeltaTime);
            _visual.Pressed = _pressed;
            SetActive(_ray.gameObject, true);
        }

        static void SetActive(GameObject go, bool active)
        {
            if (go.activeSelf != active) go.SetActive(active);
        }

        bool Hysteresis(float value) => value >= (_pressed ? ReleaseThreshold : PressThreshold);

        bool IsThisSide(InputDevice device) =>
            device.usages.Contains(_left ? CommonUsages.LeftHand : CommonUsages.RightHand);

        static bool IsTracked(InputDevice device) =>
            device.TryGetChildControl<ButtonControl>("isTracked")?.isPressed ?? false;

        static bool TryReadPose(InputDevice device, string position, string rotation, ref Sample sample)
        {
            var p = device.TryGetChildControl<Vector3Control>(position);
            var r = device.TryGetChildControl<QuaternionControl>(rotation);
            if (p == null || r == null) return false;
            sample.position = p.ReadValue();
            sample.rotation = r.ReadValue();
            return true;
        }

        bool TryReadController(out Sample sample)
        {
            sample = default;
            foreach (var device in InputSystem.devices)
            {
                if (!(device is XRController) || !IsThisSide(device) || !IsTracked(device)) continue;
                // Devices without a thumbstick are hand interaction profiles, handled separately.
                var stick = device.TryGetChildControl<Vector2Control>("thumbstick");
                var trigger = device.TryGetChildControl<AxisControl>("trigger");
                if (stick == null || trigger == null) continue;
                if (!TryReadPose(device, "pointerPosition", "pointerRotation", ref sample)) continue;

                sample.pressed = Hysteresis(trigger.ReadValue());
                var scroll = stick.ReadValue();
                sample.scroll = scroll.magnitude > StickDeadZone ? scroll : Vector2.zero;
                sample.isController = true;
                return true;
            }
            return false;
        }

        bool TryReadAimHand(out Sample sample)
        {
            sample = default;
            // Meta aim extension first, then the cross-vendor hand interaction profile.
            foreach (var device in InputSystem.devices)
            {
                if (!(device is MetaAimHand aim) || !IsThisSide(aim) || !IsTracked(aim)) continue;
                if (!TryReadPose(aim, "devicePosition", "deviceRotation", ref sample)) continue;
                sample.pressed = aim.indexPressed.isPressed;
                return true;
            }
            foreach (var device in InputSystem.devices)
            {
                if (!(device is XRController) || !IsThisSide(device) || !IsTracked(device)) continue;
                var pinch = device.TryGetChildControl<AxisControl>("pointerActivateValue");
                if (pinch == null || !TryReadPose(device, "pointerPosition", "pointerRotation", ref sample)) continue;
                sample.pressed = Hysteresis(pinch.ReadValue());
                return true;
            }
            return false;
        }

        static bool IsNearCanvas(Vector3 worldPoint)
        {
            const float front = 0.12f, behind = 0.06f;
            foreach (var canvas in VrRig.WorldCanvases)
            {
                if (canvas == null || !canvas.isActiveAndEnabled) continue;
                var rect = (RectTransform)canvas.transform;
                var local = rect.InverseTransformPoint(worldPoint);
                var depth = local.z * rect.lossyScale.z; // Negative is in front of the canvas.
                if (depth > -front && depth < behind && rect.rect.Contains(local))
                    return true;
            }
            return false;
        }
    }
}
