using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 元球系统（Metaball）—— 对应“上机09 元球系统”任务 2 的 Unity 实现。
///
/// 原理：
///   1. 场景中有若干个移动的元球，每个元球对空间点 p 贡献场值  r / |p - c|；
///   2. 网格上每个点的场值为所有元球贡献之和；
///   3. 用 Marching Cubes 算法抽取场值等于等值面（isolevel）的三角网格；
///   4. 元球在边界盒内随机移动，碰到边界平面后按镜面反射反弹。
///
/// 用法：新建空场景 → 建一个空物体 → 挂上本脚本 → 按 Play。
/// 脚本会自动创建相机、网格和元球标记，无需手动搭场景。
/// </summary>
[AddComponentMenu("Physics Demo/Metaball System")]
public class MetaballDemo : MonoBehaviour
{
    [Header("网格 Grid")]
    [Tooltip("网格下标范围（与教程一致：-10 ~ 10，分辨率 0.1，世界坐标 ±1.0）")]
    public int gridMin = -10;
    public int gridMax = 10;
    public float resolution = 0.1f;

    [Header("元球 Metaball")]
    public int initialBalls = 2;
    public float minRadius = 0.04f;
    public float maxRadius = 0.11f;
    [Tooltip("每帧移动步长（教程 DAMP=0.05，按 33ms 一帧归一化）")]
    public float speed = 0.05f;
    [Tooltip("元球活动边界相对网格边缘的内缩量")]
    public float boundaryPad = 0.25f;

    [Header("等值面 Iso Surface")]
    [Tooltip("等值面阈值，教程默认 0.3")]
    public float isoLevel = 0.3f;
    public float isoStep = 0.02f;

    [Header("渲染 Render")]
    public Color surfaceColor = new Color(0.2f, 0.45f, 1f, 1f);
    public bool showBallCenters = true;
    public bool showBounds = true;

    // ---- 元球数据 ----
    private struct Ball
    {
        public Vector3 center;
        public float radius;
        public Vector3 dir;
    }

    private readonly List<Ball> _balls = new List<Ball>();
    private int _n;                          // 每轴网格点数
    private Vector3[,,] _points;             // 网格顶点坐标
    private float[,,] _values;               // 网格顶点场值
    private float _boundMin, _boundMax;

    // ---- 渲染 ----
    private Mesh _mesh;
    private MeshFilter _filter;
    private MeshRenderer _renderer;
    private readonly List<Vector3> _verts = new List<Vector3>();
    private readonly List<int> _tris = new List<int>();
    private readonly List<GameObject> _markers = new List<GameObject>();
    private LineRenderer _boundsLine;
    private Camera _cam;

    // 12 条边的两个端点编号（与教程 MarchingCubes.cpp 一致）
    private static readonly int[,] EdgeEnds = new int[12, 2]
    {
        {0, 1}, {1, 2}, {2, 3}, {3, 0},
        {4, 5}, {5, 6}, {6, 7}, {7, 4},
        {0, 4}, {1, 5}, {2, 6}, {3, 7}
    };

    void Start()
    {
        _n = gridMax - gridMin + 1;
        _points = new Vector3[_n, _n, _n];
        _values = new float[_n, _n, _n];

        // 网格顶点坐标：下标 i 对应世界坐标 i * resolution
        for (int i = 0; i < _n; i++)
            for (int j = 0; j < _n; j++)
                for (int k = 0; k < _n; k++)
                    _points[i, j, k] = new Vector3(
                        (gridMin + i) * resolution,
                        (gridMin + j) * resolution,
                        (gridMin + k) * resolution);

        _boundMin = gridMin * resolution + boundaryPad;
        _boundMax = gridMax * resolution - boundaryPad;

        BuildCamera();
        BuildMesh();
        if (showBounds) BuildBoundsBox();

        for (int i = 0; i < initialBalls; i++) AddBall();

        RebuildSurface();
        Debug.Log("[Metaball] 网格 " + _n + "^3，初始元球 " + _balls.Count +
                  " 个，等值面 " + isoLevel);
    }

    // ---------------- 元球 ----------------

    void AddBall()
    {
        float r = Random.Range(minRadius, maxRadius);
        Vector3 c = new Vector3(
            Random.Range(_boundMin, _boundMax),
            Random.Range(_boundMin, _boundMax),
            Random.Range(_boundMin, _boundMax));
        Ball b = new Ball
        {
            center = c,
            radius = r,
            dir = Random.onUnitSphere
        };
        _balls.Add(b);

        if (showBallCenters)
        {
            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "BallCenter";
            marker.transform.localScale = Vector3.one * 0.06f;
            marker.GetComponent<Renderer>().sharedMaterial =
                SolidMaterial(new Color(0.85f, 0.2f, 0.2f, 1f));
            Object.Destroy(marker.GetComponent<Collider>());
            _markers.Add(marker);
        }
    }

    void StepBalls(float dt)
    {
        // 以 33ms（30fps）为一帧做归一化，保证不同帧率速度一致
        float frameScale = dt / 0.033f;

        for (int i = 0; i < _balls.Count; i++)
        {
            Ball b = _balls[i];
            b.center += b.dir * speed * frameScale;

            // 六个边界平面镜面反射
            Reflect(ref b, new Vector3(_boundMin, 0, 0), Vector3.right);
            Reflect(ref b, new Vector3(_boundMax, 0, 0), Vector3.left);
            Reflect(ref b, new Vector3(0, _boundMin, 0), Vector3.up);
            Reflect(ref b, new Vector3(0, _boundMax, 0), Vector3.down);
            Reflect(ref b, new Vector3(0, 0, _boundMin), Vector3.forward);
            Reflect(ref b, new Vector3(0, 0, _boundMax), Vector3.back);

            if (b.dir.sqrMagnitude < 1e-6f) b.dir = Vector3.one;
            b.dir.Normalize();
            _balls[i] = b;
        }
    }

    /// <summary>碰到边界平面时，把方向沿平面法向镜面反射。</summary>
    void Reflect(ref Ball b, Vector3 plane, Vector3 normal)
    {
        float d = Vector3.Dot(b.center - plane, normal);
        if (d < b.radius)
            b.dir -= 2f * normal * Vector3.Dot(normal, b.dir);
    }

    // ---------------- 场值 + Marching Cubes ----------------

    void ComputeField()
    {
        for (int i = 0; i < _n; i++)
            for (int j = 0; j < _n; j++)
                for (int k = 0; k < _n; k++)
                {
                    Vector3 p = _points[i, j, k];
                    float v = 0f;
                    for (int m = 0; m < _balls.Count; m++)
                    {
                        float dist = Vector3.Distance(p, _balls[m].center);
                        v += _balls[m].radius / Mathf.Max(dist, 1e-5f);
                    }
                    _values[i, j, k] = v;
                }
    }

    void RebuildSurface()
    {
        ComputeField();

        _verts.Clear();
        _tris.Clear();

        Vector3[] corners = new Vector3[8];
        float[] cv = new float[8];
        Vector3[] edgeVerts = new Vector3[12];

        for (int i = 0; i < _n - 1; i++)
            for (int j = 0; j < _n - 1; j++)
                for (int k = 0; k < _n - 1; k++)
                {
                    corners[0] = _points[i,     j,     k];
                    corners[1] = _points[i + 1, j,     k];
                    corners[2] = _points[i + 1, j,     k + 1];
                    corners[3] = _points[i,     j,     k + 1];
                    corners[4] = _points[i,     j + 1, k];
                    corners[5] = _points[i + 1, j + 1, k];
                    corners[6] = _points[i + 1, j + 1, k + 1];
                    corners[7] = _points[i,     j + 1, k + 1];

                    cv[0] = _values[i,     j,     k];
                    cv[1] = _values[i + 1, j,     k];
                    cv[2] = _values[i + 1, j,     k + 1];
                    cv[3] = _values[i,     j,     k + 1];
                    cv[4] = _values[i,     j + 1, k];
                    cv[5] = _values[i + 1, j + 1, k];
                    cv[6] = _values[i + 1, j + 1, k + 1];
                    cv[7] = _values[i,     j + 1, k + 1];

                    int cubeIndex = 0;
                    if (cv[0] < isoLevel) cubeIndex |= 1;
                    if (cv[1] < isoLevel) cubeIndex |= 2;
                    if (cv[2] < isoLevel) cubeIndex |= 4;
                    if (cv[3] < isoLevel) cubeIndex |= 8;
                    if (cv[4] < isoLevel) cubeIndex |= 16;
                    if (cv[5] < isoLevel) cubeIndex |= 32;
                    if (cv[6] < isoLevel) cubeIndex |= 64;
                    if (cv[7] < isoLevel) cubeIndex |= 128;

                    int mask = MarchingCubesTables.EdgeTable[cubeIndex];
                    if (mask == 0) continue;

                    // 求每条被穿越边的交点
                    for (int e = 0; e < 12; e++)
                    {
                        if ((mask & (1 << e)) == 0) continue;
                        int a = EdgeEnds[e, 0];
                        int b = EdgeEnds[e, 1];
                        edgeVerts[e] = Interpolate(corners[a], corners[b], cv[a], cv[b]);
                    }

                    // 按三角表输出三角形
                    for (int t = 0; t < 16; t += 3)
                    {
                        int e0 = MarchingCubesTables.TriTable[cubeIndex, t];
                        if (e0 == -1) break;
                        int e1 = MarchingCubesTables.TriTable[cubeIndex, t + 1];
                        int e2 = MarchingCubesTables.TriTable[cubeIndex, t + 2];

                        int start = _verts.Count;
                        _verts.Add(edgeVerts[e0]);
                        _verts.Add(edgeVerts[e1]);
                        _verts.Add(edgeVerts[e2]);
                        _tris.Add(start); _tris.Add(start + 1); _tris.Add(start + 2);
                    }
                }

        _mesh.Clear();
        _mesh.vertices = _verts.ToArray();
        _mesh.triangles = _tris.ToArray();
        _mesh.RecalculateNormals();
        _mesh.RecalculateBounds();
    }

    /// <summary>线性插值等值面在边上的交点位置。</summary>
    Vector3 Interpolate(Vector3 p1, Vector3 p2, float v1, float v2)
    {
        const float eps = 1e-6f;
        if (Mathf.Abs(isoLevel - v1) < eps) return p1;
        if (Mathf.Abs(isoLevel - v2) < eps) return p2;
        if (Mathf.Abs(v1 - v2) < eps) return p1;

        float mu = (isoLevel - v1) / (v2 - v1);
        return p1 + mu * (p2 - p1);
    }

    // ---------------- 场景搭建 ----------------

    void BuildCamera()
    {
        _cam = Camera.main;
        if (_cam == null)
        {
            var camGo = new GameObject("MetaballDemoCamera");
            _cam = camGo.AddComponent<Camera>();
        }
        _cam.transform.position = new Vector3(0f, 0f, 4f);
        _cam.transform.LookAt(Vector3.zero);
        _cam.fieldOfView = 50f;
        _cam.clearFlags = CameraClearFlags.SolidColor;
        _cam.backgroundColor = Color.white;
    }

    void BuildMesh()
    {
        var meshGo = new GameObject("MetaballSurface");
        meshGo.transform.SetParent(transform, false);
        _filter = meshGo.AddComponent<MeshFilter>();
        _renderer = meshGo.AddComponent<MeshRenderer>();
        _mesh = new Mesh { name = "MetaballMesh" };
        _mesh.MarkDynamic();
        _filter.mesh = _mesh;
        _renderer.sharedMaterial = SurfaceMaterial();
        _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _renderer.receiveShadows = false;
    }

    void BuildBoundsBox()
    {
        // 网格世界范围 ±1.0，画一个线框边界盒
        float s = (gridMax * resolution);
        var boxGo = new GameObject("BoundsBox");
        boxGo.transform.SetParent(transform, false);
        _boundsLine = boxGo.AddComponent<LineRenderer>();
        _boundsLine.useWorldSpace = true;
        _boundsLine.positionCount = 24;
        _boundsLine.widthMultiplier = 0.003f;
        _boundsLine.sharedMaterial = RopeLikeMaterial(new Color(0.5f, 0.5f, 0.5f, 1f));

        Vector3[] p = new Vector3[8]
        {
            new Vector3(-s,-s,-s), new Vector3( s,-s,-s),
            new Vector3( s, s,-s), new Vector3(-s, s,-s),
            new Vector3(-s,-s, s), new Vector3( s,-s, s),
            new Vector3( s, s, s), new Vector3(-s, s, s)
        };
        int[] edges = { 0,1, 1,2, 2,3, 3,0, 4,5, 5,6, 6,7, 7,4, 0,4, 1,5, 2,6, 3,7 };
        for (int e = 0; e < 24; e++)
            _boundsLine.SetPosition(e, p[edges[e]]);
    }

    Material SurfaceMaterial()
    {
        Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        if (sh == null) sh = Shader.Find("Standard");
        var mat = new Material(sh);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", surfaceColor);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", surfaceColor);
        if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0f); // 双面，避免三角朝向问题
        return mat;
    }

    Material RopeLikeMaterial(Color color)
    {
        Shader sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        if (sh == null) sh = Shader.Find("Standard");
        var mat = new Material(sh);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
        return mat;
    }

    /// <summary>3D 实体小球用的纯色不透明材质。</summary>
    Material SolidMaterial(Color color)
    {
        Shader sh = Shader.Find("Unlit/Color");
        if (sh == null) sh = Shader.Find("Standard");
        var mat = new Material(sh);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
        return mat;
    }

    // ---------------- 帧循环 ----------------

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Space)) AddBall();
        if (Input.GetKeyDown(KeyCode.LeftArrow)) isoLevel = Mathf.Max(0f, isoLevel - isoStep);
        if (Input.GetKeyDown(KeyCode.RightArrow)) isoLevel += isoStep;

        StepBalls(Time.deltaTime);
        RebuildSurface();

        // 同步元球标记位置
        for (int i = 0; i < _markers.Count; i++)
            if (i < _balls.Count)
                _markers[i].transform.position = _balls[i].center;
    }

    void OnGUI()
    {
        GUI.Box(new Rect(10, 10, 380, 160), "元球系统 Metaball（Marching Cubes 等值面）");
        GUI.Label(new Rect(22, 36, 360, 20), "元球数量 = " + _balls.Count);
        GUI.Label(new Rect(22, 58, 360, 20), "等值面阈值 = " + isoLevel.ToString("F2"));
        GUI.Label(new Rect(22, 80, 360, 20), "网格点数 = " + _n + "^3，分辨率 = " + resolution);
        GUI.Label(new Rect(22, 102, 360, 20), "三角面片数 = " + (_tris.Count / 3));
        GUI.Label(new Rect(22, 126, 360, 20), "空格：添加元球    ← / →：减小 / 增大等值面");
        GUI.Label(new Rect(22, 148, 360, 20), "场值公式：f(p) = Σ rᵢ / |p - cᵢ|");
    }
}
