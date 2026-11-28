/*
 * File Name : EffectManager.cs
 * Author    : kota yokoyama
 * Created   : 2026/10/13
 *
 * Description :
 * ゲーム全体の3Dエフェクト管理
 * EffectDataを使用して生成、再生設定、削除を行う
 */

using UnityEngine;

public class EffectManager : MonoBehaviour
{
    public static EffectManager Instance { get; private set; }

    private void Awake()
    {
        // 既存のManagerがある場合は重複したものを削除
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;

        // シーン切り替え後もManagerを維持
        DontDestroyOnLoad(gameObject);
    }


    // =================
    // エフェクト生成
    // =================

    public void CreateEffect(EffectData effectData, Vector3 spawnPosition, Vector3 referenceScale)
    {
        if (!ValidateEffectData(
                effectData))
        {
            return;
        }

        Vector3 scaleMultiplier =
            CalculateScaleMultiplier(
                effectData.EffectScaleType,
                referenceScale
            );

        GameObject effectObject = Instantiate(
            effectData.EffectPrefab,
            spawnPosition,
            Quaternion.identity
        );

        // Prefab本来のScaleへ指定倍率を適用
        effectObject.transform.localScale =
            Vector3.Scale(
                effectObject.transform.localScale,
                scaleMultiplier
            );

        ParticleSystem[] particleSystems =
            effectObject.GetComponentsInChildren<
                ParticleSystem
            >();

        if (particleSystems.Length == 0)
        {
            Debug.LogError(
                "Particle System was not found.",
                effectObject
            );

            Destroy(effectObject);
            return;
        }

        ConfigureParticleSystems(
            particleSystems,
            effectData.IsLoop
        );

        Destroy(
            effectObject,
            Mathf.Max(
                effectData.EffectLifeTime,
                0.01f
            )
        );
    }


    // =================
    // Scale倍率計算
    // =================

    private Vector3 CalculateScaleMultiplier(EffectData.ScaleType scaleType, Vector3 referenceScale)
    {
        switch (scaleType)
        {
            case EffectData.ScaleType.Reference:
                return referenceScale;

            case EffectData.ScaleType.ReferenceMaximum:
                float maximumScale = Mathf.Max(
                    referenceScale.x,
                    referenceScale.y,
                    referenceScale.z
                );

                return Vector3.one * maximumScale;

            case EffectData.ScaleType.Original:
            default:
                return Vector3.one;
        }
    }


    // =================
    // Particle System設定
    // =================

    private void ConfigureParticleSystems( ParticleSystem[] particleSystems, bool isLoop)
    {
        foreach (ParticleSystem particleSystem
                 in particleSystems)
        {
            ParticleSystem.MainModule main =
                particleSystem.main;

            main.loop = isLoop;

            // エフェクトの削除はEffectManager側で管理
            main.stopAction =
                ParticleSystemStopAction.None;

            particleSystem.Play();
        }
    }


    // =================
    // EffectData確認
    // =================

    private bool ValidateEffectData(EffectData effectData)
    {
        if (effectData == null)
        {
            Debug.LogError("Effect Data is null.", this);
            return false;
        }

        if (effectData.EffectPrefab == null)
        {
            Debug.LogError( "Effect Prefab is not assigned.", effectData);
            return false;
        }

        return true;
    }
}