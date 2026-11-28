/*
 * File Name : EffectData.cs
 * Author    : kota yokoyama
 * Created   : 2026/10/13
 *
 * Description :
 * 3Dエフェクトの生成設定データ
 * Prefab、ループ、表示時間、Scale方式を保持する
 */

using UnityEngine;

[CreateAssetMenu(
    fileName = "NewEffectData",
    menuName = "Effect/Effect Data"
)]
public class EffectData : ScriptableObject
{
    public enum ScaleType
    {
        Original,
        Reference,
        ReferenceMaximum
    }

    [Header("Effect")]
    [SerializeField]
    private GameObject _effectPrefab;

    [Tooltip("エフェクトをループ再生するか")]
    [SerializeField]
    private bool _isLoop;

    [Tooltip("生成したエフェクトを削除するまでの時間")]
    [SerializeField]
    [Min(0.01f)]
    private float _effectLifeTime = 1.0f;

    [Header("Scale")]
    [Tooltip("生成時に使用するScaleの適用方法")]
    [SerializeField]
    private ScaleType _scaleType =
        ScaleType.Original;


    public GameObject EffectPrefab =>
        _effectPrefab;

    public bool IsLoop =>
        _isLoop;

    public float EffectLifeTime =>
        _effectLifeTime;

    public ScaleType EffectScaleType =>
        _scaleType;
}