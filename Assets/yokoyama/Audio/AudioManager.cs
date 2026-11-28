/*
 * File Name : AudioManager.cs
 * Author    : kota yokoyama
 * Created   : 2026/10/13
 *
 * Description :
 * ゲーム全体のサウンド管理
 * AudioDataを使用してBGMとSEの再生、停止を行う
 */

using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class AudioManager : MonoBehaviour
{
    public static AudioManager Instance { get; private set; }

    [Header("Audio Sources")]
    [SerializeField]
    private AudioSource _bgmAudioSource;


    // =================
    // Audio State
    // =================
    private readonly List<GameObject> _seAudioObjects = new();

    private Coroutine _bgmStopCoroutine;


    // =================
    // 初期化
    // =================

    private void Awake()
    {
        // 既存のManagerがある場合は重複したものを削除
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;

        // シーンを切り替えてもManagerを維持
        DontDestroyOnLoad(gameObject);

        if (_bgmAudioSource == null)
        {
            Debug.LogError("BGM Audio Source is not assigned.", this);
            return;
        }

        _bgmAudioSource.playOnAwake = false;
    }


    // =================
    // BGM再生
    // =================

    public void PlayBgm(AudioData audioData)
    {
        if (!ValidateAudioData(audioData))
        {
            return;
        }

        if (_bgmAudioSource == null)
        {
            Debug.LogError(
                "BGM Audio Source is not assigned.",
                this
            );

            return;
        }

        // 同じBGMの重複再生を防ぐ
        if (_bgmAudioSource.isPlaying &&
            _bgmAudioSource.clip ==
            audioData.AudioClip)
        {
            return;
        }

        StopBgm();

        ApplyAudioData(
            _bgmAudioSource,
            audioData
        );

        _bgmAudioSource.Play();

        if (audioData.UsePlayDuration)
        {
            _bgmStopCoroutine =
                StartCoroutine(
                    StopBgmAfterDelay(
                        audioData.PlayDuration
                    )
                );
        }
    }


    // =================
    // BGM停止
    // =================

    public void StopBgm()
    {
        if (_bgmStopCoroutine != null)
        {
            StopCoroutine(
                _bgmStopCoroutine
            );

            _bgmStopCoroutine = null;
        }

        if (_bgmAudioSource == null)
            return;

        _bgmAudioSource.Stop();
        _bgmAudioSource.clip = null;
    }


    // =================
    // BGM遅延停止
    // =================

    private IEnumerator StopBgmAfterDelay(
        float playDuration)
    {
        yield return new WaitForSeconds(
            Mathf.Max(
                playDuration,
                0.01f
            )
        );

        _bgmStopCoroutine = null;

        StopBgm();
    }


    // =================
    // SE再生
    // =================

    public void PlaySe(
        AudioData audioData,
        Vector3 playPosition)
    {
        if (!ValidateAudioData(
                audioData))
        {
            return;
        }

        GameObject audioObject =
            new GameObject(
                $"SE_{audioData.AudioClip.name}"
            );

        // AudioManagerが生成したSEを子階層で管理
        audioObject.transform.SetParent(
            transform
        );

        audioObject.transform.position =
            playPosition;

        AudioSource audioSource =
            audioObject.AddComponent<AudioSource>();

        ApplyAudioData(
            audioSource,
            audioData
        );

        _seAudioObjects.Add(
            audioObject
        );

        audioSource.Play();

        if (audioData.UsePlayDuration)
        {
            StartCoroutine(
                DestroySeAfterDelay(
                    audioObject,
                    audioData.PlayDuration
                )
            );

            return;
        }

        // 非ループ音はAudioClipの再生終了後に削除
        if (!audioData.IsLoop)
        {
            float pitch =
                Mathf.Max(
                    Mathf.Abs(
                        audioData.Pitch
                    ),
                    0.01f
                );

            float playDuration =
                audioData.AudioClip.length /
                pitch;

            StartCoroutine(
                DestroySeAfterDelay(
                    audioObject,
                    playDuration
                )
            );
        }
    }


    // =================
    // SE遅延削除
    // =================

    private IEnumerator DestroySeAfterDelay(
        GameObject audioObject,
        float playDuration)
    {
        yield return new WaitForSeconds(
            Mathf.Max(
                playDuration,
                0.01f
            )
        );

        DestroySe(
            audioObject
        );
    }


    // =================
    // SE削除
    // =================

    private void DestroySe(
        GameObject audioObject)
    {
        if (audioObject == null)
            return;

        _seAudioObjects.Remove(
            audioObject
        );

        Destroy(
            audioObject
        );
    }


    // =================
    // 全SE停止
    // =================

    public void StopAllSe()
    {
        for (int index =
                 _seAudioObjects.Count - 1;
             index >= 0;
             index--)
        {
            GameObject audioObject =
                _seAudioObjects[index];

            if (audioObject != null)
            {
                Destroy(
                    audioObject
                );
            }
        }

        _seAudioObjects.Clear();
    }


    // =================
    // 全サウンド停止
    // =================

    public void StopAllSounds()
    {
        StopBgm();
        StopAllSe();
    }


    // =================
    // AudioData適用
    // =================

    private void ApplyAudioData(
        AudioSource audioSource,
        AudioData audioData)
    {
        audioSource.clip =
            audioData.AudioClip;

        audioSource.loop =
            audioData.IsLoop;

        audioSource.volume =
            audioData.Volume;

        audioSource.pitch =
            audioData.Pitch;

        audioSource.spatialBlend =
            audioData.SpatialBlend;

        audioSource.playOnAwake =
            false;

        audioSource.outputAudioMixerGroup =
            audioData.OutputMixerGroup;
    }


    // =================
    // AudioData確認
    // =================

    private bool ValidateAudioData(
        AudioData audioData)
    {
        if (audioData == null)
        {
            Debug.LogError(
                "Audio Data is null.",
                this
            );

            return false;
        }

        if (audioData.AudioClip == null)
        {
            Debug.LogError(
                "Audio Clip is not assigned.",
                audioData
            );

            return false;
        }

        return true;
    }
}