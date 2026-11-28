using Team3.Game.Client;
using Team3.Game.Network;
using Team3.Market;
using UnityEngine;

public class PortfolioSePlayer : MonoBehaviour
{
    [SerializeField] private AudioData _buySe;
    [SerializeField] private AudioData _sellSe;

    private ClientMarketState _state;

    private void Start()
    {
        var session = MarketSession.Instance;
        if (session == null)
        {
            Debug.LogError("[SE] MarketSession.Instance が null");
            return;
        }
        _state = session.LocalState;
        _state.OrderSucceeded += OnOrderSucceeded;
    }

    private void OnDestroy()
    {
        if (_state != null) _state.OrderSucceeded -= OnOrderSucceeded;
    }

    private void OnOrderSucceeded(TradeReceiptData receipt)
    {
        Debug.Log($"[SE] order success qty={receipt.Quantity}");
        var se = receipt.Quantity > 0 ? _buySe : _sellSe;
        if (se == null || AudioManager.Instance == null) return;
        AudioManager.Instance.PlaySe(se, Vector3.zero);
    }
}