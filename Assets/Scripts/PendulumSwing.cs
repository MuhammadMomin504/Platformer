using UnityEngine;

namespace CharacterCustomisationPotionRush
{
    /// <summary>
    /// Makes a dangling ornament (a charm hanging from a hat, an earring, a lantern on a staff) swing with the
    /// character's movement. The object's pivot is the hanging point; a weight <see cref="Length"/> below it is
    /// simulated as a damped pendulum under gravity, pulled softly back to the rest pose, and the object is
    /// turned to point at it. Runs after animation, so it reacts to whatever the skeleton did this frame.
    /// </summary>
    [DisallowMultipleComponent]
    public class PendulumSwing : MonoBehaviour
    {
        [Tooltip("Axis, in this object's own space, that points from the pivot to the weight when at rest.")]
        public Vector3 HangAxis = Vector3.down;

        [Tooltip("Distance from the pivot to the weight's centre, in this object's own units.")]
        public float Length = 0.09f;

        [Tooltip("Gravity on the weight, in world units per second squared.")]
        public float Gravity = 9.81f;

        [Tooltip("How strongly the weight is pulled back towards its rest pose. Higher swings faster and less far.")]
        public float Stiffness = 30f;

        [Tooltip("Fraction of the swing speed lost per 1/60 s. Higher settles sooner.")]
        [Range(0f, 1f)]
        public float Damping = 0.06f;

        [Tooltip("Largest angle the ornament may swing away from its rest pose, in degrees.")]
        [Range(0f, 180f)]
        public float MaxAngle = 75f;

        private Quaternion _restLocalRotation;
        private Vector3 _weight;
        private Vector3 _previousWeight;
        private bool _initialised;

        private void OnDisable()
        {
            if (_initialised)
            {
                transform.localRotation = _restLocalRotation;
            }

            _initialised = false;
        }

        private void LateUpdate()
        {
            Step(Time.deltaTime);
        }

        /// <summary>Advances the swing by <paramref name="deltaTime"/> seconds and turns the object to match.</summary>
        public void Step(float deltaTime)
        {
            if (!_initialised)
            {
                _restLocalRotation = transform.localRotation;
            }

            Quaternion parentRotation = transform.parent != null ? transform.parent.rotation : Quaternion.identity;
            Quaternion restRotation = parentRotation * _restLocalRotation;
            Vector3 pivot = transform.position;
            Vector3 restDirection = (restRotation * HangAxis).normalized;
            float length = Length * transform.lossyScale.y;
            Vector3 restWeight = pivot + restDirection * length;

            // Start at rest, and snap back after a teleport instead of whipping across the level.
            if (!_initialised || (_weight - pivot).sqrMagnitude > length * length * 100f)
            {
                _weight = _previousWeight = restWeight;
                _initialised = true;
            }

            if (deltaTime > 0f)
            {
                float dt = Mathf.Min(deltaTime, 1f / 20f);
                Vector3 velocity = (_weight - _previousWeight) * Mathf.Pow(1f - Damping, dt * 60f);
                Vector3 acceleration = Vector3.down * Gravity + (restWeight - _weight) * Stiffness;
                _previousWeight = _weight;
                _weight += velocity + acceleration * (dt * dt);
            }

            // Keep the weight on its string, within the allowed swing.
            Vector3 direction = _weight - pivot;
            direction = direction.sqrMagnitude > 1e-12f ? direction.normalized : restDirection;
            float angle = Vector3.Angle(restDirection, direction);
            if (angle > MaxAngle)
            {
                direction = Vector3.Slerp(restDirection, direction, MaxAngle / angle);
            }

            _weight = pivot + direction * length;
            transform.rotation = Quaternion.FromToRotation(restDirection, direction) * restRotation;
        }
    }
}
