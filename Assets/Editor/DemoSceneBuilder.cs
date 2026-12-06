#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// 一键生成元球演示场景，省去手动搭场景。
/// 菜单位置：Tools → 元球系统演示 → 生成演示场景
/// </summary>
public static class DemoSceneBuilder
{
    [MenuItem("Tools/元球系统演示/生成演示场景")]
    public static void BuildScene()
    {
        string folder = "Assets/Scenes";
        if (!AssetDatabase.IsValidFolder(folder))
            AssetDatabase.CreateFolder("Assets", "Scenes");

        string path = folder + "/MetaballDemo.unity";
        if (System.IO.File.Exists(path))
        {
            if (!EditorUtility.DisplayDialog("场景已存在", path + " 已存在，是否覆盖？", "覆盖", "取消"))
                return;
        }

        // 默认场景（带相机和灯光），脚本内部会再配置相机
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

        var go = new GameObject("MetaballDemo");
        go.AddComponent<MetaballDemo>();

        EditorSceneManager.SaveScene(scene, path);
        AssetDatabase.Refresh();
        EditorUtility.DisplayDialog(
            "生成完成",
            "已生成：\nAssets/Scenes/MetaballDemo.unity\n\n打开场景后按 Play 即可看到元球等值面。",
            "好");
    }
}
#endif
