using UnityEngine;
using System.Collections;

/// <summary>
/// ParrySpark — éclat PROVISOIRE de parade, fait sans asset : quelques traits qui
/// jaillissent du point de contact, grandissent puis s'effacent (~0.15 s), sans flash.
/// À remplacer plus tard par un vrai sprite/VFX d'éclat.
///
/// Usage : ParrySpark.Spawn(worldPos);  (auto-détruit)
/// </summary>
public class ParrySpark : MonoBehaviour
{
    private const int Rays = 6;
    private const float Life = 0.15f;
    private const float MaxLen = 0.45f;
    private const float Width = 0.05f;
    private const int SortOrder = 500; // au-dessus des sprites de jeu

    public static void Spawn(Vector3 worldPos)
    {
        var go = new GameObject("ParrySpark");
        go.transform.position = worldPos;
        go.AddComponent<ParrySpark>();
    }

    private LineRenderer[] _rays;
    private Vector3[] _dirs;

    private void Start()
    {
        var mat = new Material(Shader.Find("Sprites/Default"));
        _rays = new LineRenderer[Rays];
        _dirs = new Vector3[Rays];

        for (int i = 0; i < Rays; i++)
        {
            float ang = (360f / Rays) * i + Random.Range(-12f, 12f);
            float rad = ang * Mathf.Deg2Rad;
            _dirs[i] = new Vector3(Mathf.Cos(rad), Mathf.Sin(rad), 0f);

            var child = new GameObject("ray" + i);
            child.transform.SetParent(transform, false);
            var lr = child.AddComponent<LineRenderer>();
            lr.material = mat;
            lr.useWorldSpace = false;
            lr.positionCount = 2;
            lr.numCapVertices = 1;
            lr.sortingOrder = SortOrder;
            lr.startColor = lr.endColor = Color.white;
            _rays[i] = lr;
        }

        StartCoroutine(Run());
    }

    private IEnumerator Run()
    {
        float t = 0f;
        while (t < Life)
        {
            t += Time.deltaTime;
            float u = Mathf.Clamp01(t / Life);
            float len = Mathf.Lerp(0.1f, MaxLen, u) * 0.5f; // premiere moitie jaillit...
            float inner = Mathf.Lerp(0f, MaxLen * 0.55f, u); // ...puis le trait se detache du centre
            float alpha = 1f - u;
            float w = Width * (1f - u);

            for (int i = 0; i < Rays; i++)
            {
                var lr = _rays[i];
                if (lr == null) continue;
                lr.SetPosition(0, _dirs[i] * inner);
                lr.SetPosition(1, _dirs[i] * (inner + len));
                var c = new Color(1f, 1f, 1f, alpha);
                lr.startColor = lr.endColor = c;
                lr.startWidth = lr.endWidth = Mathf.Max(0.005f, w);
            }
            yield return null;
        }
        Destroy(gameObject);
    }
}
