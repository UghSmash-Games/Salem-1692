/*
* AUTHOR: Ron Bresett
* REFERENCES:
* NOTES:
*   Primary Purpose: AI behavior controller subclassing Player.
*   Responsibilities:
*        • Override input-based behavior
*        • Execute strategy logic
*   Access Requirements:
*        • GamePhaseManager
*        • HandManager

* TODO: Implement AI Behaviors
*    • Start with basic logic → suspicion → tactics

* FIXME: [Known bugs or issues]
*/
using System.Collections;
using Salem.Cards;
using Salem.Data;
using Salem.Deck;
using Salem.GameFlow;
using Salem.Managers.Hands;
using UnityEngine;

namespace Salem.Players
{
    [RequireComponent(typeof(Player))]
    public class AIPlayer : Player
    {
        #region Vars
        [SerializeField] private float aiThinkDelay = 1.5f;
        [SerializeField] private Player player;
        [SerializeField] private DeckManager deckManager;
        #endregion

        // Editor-only, and that is the whole problem this class used to have: an AI seat is a PREFAB
        // instantiated at runtime (NetworkGameCoordinator.aiPlayerPrefab), so OnValidate never runs
        // for the instance that actually plays. Anything required at runtime must therefore be
        // resolved in Awake as well, not here. This stays only as an Editor convenience for someone
        // inspecting the prefab.
        void OnValidate()
        {
            if (!player) player = GetComponent<Player>();
            if (!deckManager) deckManager = FindFirstObjectByType<DeckManager>();
        }

        void Awake()
        {
            // Resolved here, not merely in OnValidate, for the reason above. Both AI prefabs predate
            // these fields and do not serialize them at all (they are absent from the YAML, not
            // null), so an instantiated AI starts with both unset no matter what the Inspector shows.
            if (!player) player = GetComponent<Player>();
            if (!deckManager) deckManager = FindFirstObjectByType<DeckManager>();
        }

        #region Accessor Functions
        public IEnumerator TakeTurnOnce()
        {
            //Debug.Log("Starting AI Turn Logic");
            if (player.IsHuman) yield break;

            yield return AITurnSequencer.ExecuteTurn(player, deckManager, aiThinkDelay, false);
        }
        #endregion

        #region Helper Functions
        void OnEnable()
        {
            // Disable itself if this player is human
            if (player != null && player.IsHuman) enabled = false;
        }
        #endregion
    }
}