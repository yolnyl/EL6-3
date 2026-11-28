/*
 * File Name : AudioData.cs
 * Author    : kota yokoyama
 * Created   : 2026/10/13
 *
 * Description :
 * サウンドの再生設定データ
 * AudioClip、ループ、再生時間、音量などを保持する
 */

using UnityEngine;
using UnityEngine.Audio;

[CreateAssetMenu(
    fileName = "NewAudioData",
    menuName = "Audio/Audio Data"
)]
public class AudioData : ScriptableObject
{
    [Header("Audio")]
    [SerializeField]
    private AudioClip _audioClip;

    [Tooltip("サウンドをループ再生するか")]
    [SerializeField]
    private bool _isLoop;

    [Tooltip("指定時間後にサウンドを停止するか")]
    [SerializeField]
    private bool _usePlayDuration;

    [Tooltip("サウンドを停止するまでの時間")]
    [SerializeField]
    [Min(0.01f)]
    private float _playDuration = 1.0f;

    [Header("Audio Settings")]
    [Tooltip("サウンドの音量")]
    [SerializeField]
    [Range(0.0f, 1.0f)]
    private float _volume = 1.0f;

    [Tooltip("サウンドの再生速度と音程")]
    [SerializeField]
    [Range(-3.0f, 3.0f)]
    private float _pitch = 1.0f;

    [Tooltip("0で2D、1で3Dサウンド")]
    [SerializeField]
    [Range(0.0f, 1.0f)]
    private float _spatialBlend = 1.0f;

    [SerializeField]
    private AudioMixerGroup _outputMixerGroup;  // BGM or SE


    // ===================
    // 参照
    // ===================
    public AudioClip AudioClip => _audioClip;

    public bool IsLoop => _isLoop;

    public bool UsePlayDuration => _usePlayDuration;

    public float PlayDuration => _playDuration;

    public float Volume => _volume;

    public float Pitch => _pitch;

    public float SpatialBlend => _spatialBlend;

    public AudioMixerGroup OutputMixerGroup => _outputMixerGroup;
}