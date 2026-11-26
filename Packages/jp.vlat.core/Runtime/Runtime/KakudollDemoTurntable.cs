using UnityEngine;

namespace VLat.Runtime
{
    /// <summary>デモ用: Cameraを頭のまわりで回します（視点依存の変化を見るため）。製品の機能ではありません。</summary>
    [AddComponentMenu("Kakudoll/Demo Turntable")]
    public sealed class KakudollDemoTurntable : MonoBehaviour
    {
        [SerializeField] private Transform _target;
        [SerializeField] private float _distance = 0.9f;
        [SerializeField, Tooltip("度/秒")] private float _speed = 20f;
        private float _yaw;

        /// <summary>回る中心・距離・速さを設定します。</summary>
        /// <param name="target">中心（頭部）。</param>
        /// <param name="distance">距離（m）。</param>
        /// <param name="speed">角速度（度/秒）。</param>
        public void Configure(Transform target, float distance, float speed)
        {
            _target = target;
            _distance = distance;
            _speed = speed;
        }

        private void Update()
        {
            if (_target == null) return;
            _yaw = (_yaw + _speed * Time.deltaTime) % 360f;
            var direction = _target.rotation * (Quaternion.Euler(-5f, _yaw, 0f) * Vector3.forward);
            transform.position = _target.position + direction * _distance;
            transform.LookAt(_target.position, _target.up);
        }
    }
}
