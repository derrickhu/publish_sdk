using System.Collections;
using UnityEngine;

namespace Gp.PublishSdk
{
    public sealed class PublishCoroutineRunner : MonoBehaviour
    {
        private static PublishCoroutineRunner _instance;

        public static PublishCoroutineRunner Instance
        {
            get
            {
                if (_instance != null) return _instance;
                var go = new GameObject("GpPublishSdkRunner");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<PublishCoroutineRunner>();
                return _instance;
            }
        }

        public static Coroutine Run(IEnumerator routine)
        {
            if (routine == null || !Application.isPlaying) return null;
            return Instance.StartCoroutine(routine);
        }
    }
}
