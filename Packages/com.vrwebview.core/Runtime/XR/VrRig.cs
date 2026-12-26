using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.UI;
using UnityEngine.XR.Management;

namespace VrWebView
{
    /// <summary>XR rig built entirely from code. Falls back to a mouse-driven desktop camera without a headset.</summary>
    public class VrRig : MonoBehaviour
    {
        const float DesktopEyeHeight = 1.6f;
        const float CanvasScanInterval = 0.5f;

        public Camera Camera { get; private set; }
        public bool IsXrActive { get; private set; }

        /// <summary>Root world-space canvases, refreshed periodically. Used for poke proximity.</summary>
        public static readonly List<Canvas> WorldCanvases = new List<Canvas>();

        float _nextCanvasScan;
        Material _material;

        public static VrRig Create(bool handTracking, Color background)
        {
            // Components are configured while inactive so that their OnEnable sees the final values.
            var root = new GameObject("XR Rig");
            root.SetActive(false);
            var rig = root.AddComponent<VrRig>();
            rig.Build(handTracking, background);
            root.SetActive(true);
            return rig;
        }

        void Build(bool handTracking, Color background)
        {
            var settings = XRGeneralSettings.Instance;
            IsXrActive = settings != null && settings.Manager != null && settings.Manager.activeLoader != null;

            var offset = new GameObject("Camera Offset").transform;
            offset.SetParent(transform, false);

            BuildCamera(offset, background);

            var origin = gameObject.AddComponent<XROrigin>();
            origin.Origin = gameObject;
            origin.CameraFloorOffsetObject = offset.gameObject;
            origin.Camera = Camera;
            origin.CameraYOffset = 0f;
            origin.RequestedTrackingOriginMode = IsXrActive
                ? XROrigin.TrackingOriginMode.Floor
                : XROrigin.TrackingOriginMode.NotSpecified;

            gameObject.AddComponent<XRInteractionManager>();
            // The UI module must exist before any interactor is enabled, interactors register with it.
            BuildEventSystem();

            if (!IsXrActive) return;

            // "Sprites/Default" is unlit, supports single pass instancing and works in URP.
            _material = new Material(Shader.Find("Sprites/Default"));
            new GameObject("Left Hand").AddComponent<VrPointer>().Initialize(offset, true, handTracking, _material);
            new GameObject("Right Hand").AddComponent<VrPointer>().Initialize(offset, false, handTracking, _material);
        }

        void BuildCamera(Transform parent, Color background)
        {
            // Any other screen camera would fight with the headset camera.
            foreach (var other in FindObjectsByType<Camera>(FindObjectsSortMode.None))
                if (other.targetTexture == null)
                    other.gameObject.SetActive(false);

            var go = new GameObject("Main Camera") { tag = "MainCamera" };
            go.transform.SetParent(parent, false);
            Camera = go.AddComponent<Camera>();
            Camera.clearFlags = CameraClearFlags.SolidColor;
            Camera.backgroundColor = background;
            Camera.nearClipPlane = 0.02f;
            Camera.farClipPlane = 100f;
            go.AddComponent<AudioListener>();

            if (!IsXrActive)
            {
                go.transform.localPosition = new Vector3(0f, DesktopEyeHeight, 0f);
                return;
            }

            var driver = go.AddComponent<TrackedPoseDriver>();
            driver.positionInput = Action("Head Position", "<XRHMD>/centerEyePosition", "Vector3");
            driver.rotationInput = Action("Head Rotation", "<XRHMD>/centerEyeRotation", "Quaternion");
            driver.ignoreTrackingState = true;
        }

        static InputActionProperty Action(string name, string binding, string controlType) =>
            new InputActionProperty(new InputAction(name, InputActionType.Value, binding, expectedControlType: controlType));

        void BuildEventSystem()
        {
            var eventSystem = EventSystem.current != null ? EventSystem.current : FindAnyObjectByType<EventSystem>();
            if (eventSystem == null)
            {
                var go = new GameObject("EventSystem");
                go.transform.SetParent(transform, false);
                eventSystem = go.AddComponent<EventSystem>();
            }

            foreach (var module in eventSystem.GetComponents<BaseInputModule>())
                if (!(module is XRUIInputModule))
                    DestroyImmediate(module);

            var ui = eventSystem.GetComponent<XRUIInputModule>();
            if (ui == null) ui = eventSystem.gameObject.AddComponent<XRUIInputModule>();
            ui.enableXRInput = true;
            ui.enableMouseInput = true;
            // Scroll values are sent in mouse-wheel notches, see VrPointer.
            ui.trackedScrollDeltaMultiplier = 1f;
        }

        void LateUpdate()
        {
            if (Time.unscaledTime < _nextCanvasScan) return;
            _nextCanvasScan = Time.unscaledTime + CanvasScanInterval;
            PrepareCanvases();
        }

        /// <summary>World-space canvases need an event camera and a tracked device raycaster to receive XR input.</summary>
        void PrepareCanvases()
        {
            WorldCanvases.Clear();
            foreach (var canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                if (canvas.rootCanvas.renderMode != RenderMode.WorldSpace) continue;
                if (canvas.isRootCanvas) WorldCanvases.Add(canvas);
                if (canvas.worldCamera == null) canvas.worldCamera = Camera;
                if (!canvas.TryGetComponent<GraphicRaycaster>(out _))
                    canvas.gameObject.AddComponent<GraphicRaycaster>();
                if (!canvas.TryGetComponent<TrackedDeviceGraphicRaycaster>(out _))
                    canvas.gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
            }
        }

        void OnDestroy()
        {
            if (_material != null) Destroy(_material);
        }
    }
}
