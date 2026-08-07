using UnityEngine;
using UnityEngine.UI;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Small runtime binding for the existing score Text. It contains no game
    /// rules: SnakeGameSession remains the single owner of score and state.
    /// </summary>
    [DefaultExecutionOrder(-80)]
    public sealed class SnakeHud : MonoBehaviour
    {
        [SerializeField] private Text scoreText;
        [SerializeField] private Text statusText;
        [SerializeField] private string scorePrefix = "Счёт ";
        [SerializeField] private string pausedText = "Пауза";
        [SerializeField] private string gameOverText = "Игра окончена";

        private SnakeGameSession session;

        public Text ScoreText => scoreText;
        public Text StatusText => statusText;

        private void Awake()
        {
            ResolveTextReferences();
        }

        public void Bind(SnakeGameSession owner)
        {
            if (owner == null)
                return;
            if (session == owner)
            {
                Refresh(owner);
                return;
            }

            Unbind(session);
            session = owner;
            owner.ScoreChanged += HandleScoreChanged;
            owner.StateChanged += HandleStateChanged;
            Refresh(owner);
        }

        public void Unbind(SnakeGameSession owner)
        {
            if (owner == null || session != owner)
                return;
            owner.ScoreChanged -= HandleScoreChanged;
            owner.StateChanged -= HandleStateChanged;
            session = null;
        }

        public void Refresh(SnakeGameSession owner)
        {
            if (owner == null)
                return;
            ResolveTextReferences();
            if (scoreText != null)
                scoreText.text = scorePrefix + owner.Score;

            if (statusText == null)
                return;
            bool visible = owner.State != SnakeGameSession.GameState.Playing;
            statusText.enabled = visible;
            statusText.text = owner.State == SnakeGameSession.GameState.Paused
                ? pausedText
                : gameOverText;
        }

        private void HandleScoreChanged(int value)
        {
            if (scoreText != null)
                scoreText.text = scorePrefix + value;
        }

        private void HandleStateChanged(SnakeGameSession.GameState value)
        {
            if (session != null)
                Refresh(session);
        }

        private void ResolveTextReferences()
        {
            Text[] texts = GetComponentsInChildren<Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                Text candidate = texts[i];
                if (candidate == null)
                    continue;
                if (scoreText == null && candidate.name.IndexOf("score", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    scoreText = candidate;
                else if (statusText == null && candidate.name.IndexOf("status", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    statusText = candidate;
            }
        }
    }
}
