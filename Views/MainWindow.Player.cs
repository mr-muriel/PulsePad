using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>
    /// Плеер треков внизу окна: пауза, перемотка, предыдущий/следующий, повтор, случайный порядок, автопереход.
    /// Управляет только «треками» — звуками длиннее 30 секунд. Мемы играют поверх и плеер не трогают.
    /// </summary>
    public partial class MainWindow
    {
        public const double TrackMinSeconds = 30;

        string? _track;                         // текущий трек плеера (id звука)
        List<string> _queue = new();            // очередь: треки той категории/вида, откуда включили
        readonly List<string> _history = new(); // для «назад» в случайном порядке
        double _lastProg;
        bool _fromPlayer, _seeking, _playerInit;
        readonly Random _rng = new();

        static bool IsTrack(Sound s) => s.Duration >= TrackMinSeconds && !s.Loop;

        /// <summary>Трек начал играть (с плитки, хоткея или из плеера).</summary>
        void OnTrackStarted(Sound s, bool fromPlayer)
        {
            if (_track != null && _track != s.Id)
            {
                Audio.StopKey(_track);   // плеер — одна песня за раз
                if (!fromPlayer) _history.Add(_track);
            }
            _track = s.Id;
            _lastProg = 0;
            if (!fromPlayer || _queue.Count == 0 || !_queue.Contains(s.Id)) _queue = BuildQueue(s);
            UpdatePlayerButtons();
        }

        /// <summary>Очередь: треки в том порядке, как они сейчас видны; если трек не на экране — его категория.</summary>
        List<string> BuildQueue(Sound s)
        {
            var shown = _tiles.Select(t => t.Sound).Where(IsTrack).Select(x => x.Id).ToList();
            if (shown.Contains(s.Id)) return shown;
            return Lib.Sounds.Where(x => IsTrack(x) && x.Category == s.Category)
                             .OrderByDescending(x => x.Favorite).Select(x => x.Id).ToList();
        }

        void PlayTrack(string id)
        {
            var s = Lib.Get(id);
            if (s == null) return;
            if (Audio.IsPlaying(id)) { Audio.Seek(id, 0); Audio.SetPaused(id, false); OnTrackStarted(s, true); return; }
            _fromPlayer = true;
            try { PlaySound(s); }
            finally { _fromPlayer = false; }   // PlaySound читает флаг сразу, до первого await
        }

        // ------------------------------------------------ команды
        /// <summary>Что сейчас играет в плеере (для оверлея).</summary>
        public string? NowPlayingTrack() => _track != null && Audio.IsPlaying(_track) ? Lib.Get(_track)?.Name : null;

        public void PlayerToggle()
        {
            if (_track == null || Lib.Get(_track) == null)
            {
                var first = _tiles.Select(t => t.Sound).FirstOrDefault(IsTrack)
                            ?? Lib.Sounds.FirstOrDefault(IsTrack);
                if (first == null) { Notify("Нет треков: плеер играет звуки длиннее 30 секунд (музыку из каталога, длинные откаты)"); return; }
                _queue = BuildQueue(first);
                PlayTrack(first.Id);
                return;
            }
            if (Audio.IsPlaying(_track)) Audio.SetPaused(_track, !Audio.IsPaused(_track));
            else PlayTrack(_track);
            UpdatePlayerButtons();
        }

        public void PlayerNext(bool auto)
        {
            if (_track == null) { PlayerToggle(); return; }
            if (auto && S.PlayerRepeat == "one") { PlayTrack(_track); return; }
            _queue = _queue.Where(id => Lib.Get(id) != null).ToList();
            if (_queue.Count == 0) return;
            string next;
            if (S.PlayerShuffle && _queue.Count > 1)
            {
                var pool = _queue.Where(id => id != _track && !_history.TakeLast(Math.Min(_queue.Count / 2, 20)).Contains(id)).ToList();
                if (pool.Count == 0) pool = _queue.Where(id => id != _track).ToList();
                next = pool[_rng.Next(pool.Count)];
            }
            else
            {
                int i = _queue.IndexOf(_track);
                if (i + 1 >= _queue.Count)
                {
                    if (auto && S.PlayerRepeat != "all") { UpdatePlayerButtons(); return; }   // конец очереди
                    next = _queue[0];
                }
                else next = _queue[i + 1];
            }
            _history.Add(_track);
            if (_history.Count > 200) _history.RemoveAt(0);
            PlayTrack(next);
        }

        public void PlayerPrev()
        {
            if (_track == null) { PlayerToggle(); return; }
            var s = Lib.Get(_track);
            var prog = Audio.ProgressMap();
            // больше 3 секунд от начала — сначала к началу трека, как в обычных плеерах
            if (s != null && prog.TryGetValue(_track, out double p) && p * s.Duration > 3) { Audio.Seek(_track, 0); return; }
            string? prev = null;
            while (_history.Count > 0 && prev == null)
            {
                var h = _history[^1];
                _history.RemoveAt(_history.Count - 1);
                if (Lib.Get(h) != null && h != _track) prev = h;
            }
            if (prev == null && _queue.Count > 0)
            {
                int i = _queue.IndexOf(_track);
                prev = _queue[(i - 1 + _queue.Count) % _queue.Count];
            }
            if (prev != null) PlayTrack(prev);
        }

        // ------------------------------------------------ каждый тик таймера
        void PlayerTick(Dictionary<string, double> prog)
        {
            if (!_playerInit) { _playerInit = true; UpdatePlayerButtons(); }
            if (_track == null) return;
            var s = Lib.Get(_track);
            if (s == null) { _track = null; UpdatePlayerButtons(); return; }

            if (prog.TryGetValue(_track, out double p))
            {
                _lastProg = p;
                if (!_seeking) PlayerSeek.Value = p;
                PlayerTime.Text = $"{Fmt(p * s.Duration)} / {Fmt(s.Duration)}";
                bool paused = Audio.IsPaused(_track);
                Ui.SetIcon(PlayerPlayBtn, paused ? "play-fill" : "pause-fill");
                PlayerTitle.Text = s.Name;
                return;
            }

            // трек больше не играет: доиграл сам — следующий (если включено), остановили — ждём
            bool natural = _lastProg * s.Duration >= s.Duration - 0.75 || _lastProg >= 0.985;
            _lastProg = 0;
            Ui.SetIcon(PlayerPlayBtn, "play-fill");
            PlayerSeek.Value = 0;
            PlayerTime.Text = $"0:00 / {Fmt(s.Duration)}";
            PlayerTitle.Text = s.Name;
            if (natural && (S.PlayerAuto || S.PlayerRepeat == "one")) PlayerNext(auto: true);
        }

        void UpdatePlayerButtons()
        {
            PlayerShuffleBtn.Tag = S.PlayerShuffle ? "on" : null;
            PlayerShuffleBtn.ToolTip = S.PlayerShuffle ? "Случайный порядок: вкл" : "Случайный порядок: выкл";
            PlayerRepeatBtn.Tag = S.PlayerRepeat == "off" ? null : "on";
            Ui.SetIcon(PlayerRepeatBtn, S.PlayerRepeat == "one" ? "repeat-1" : "repeat");
            PlayerRepeatBtn.ToolTip = S.PlayerRepeat switch
            {
                "all" => "Повтор: вся очередь по кругу",
                "one" => "Повтор: этот трек",
                _ => "Повтор: выкл",
            };
            PlayerAutoBtn.Tag = S.PlayerAuto ? "on" : null;
            PlayerAutoBtn.ToolTip = S.PlayerAuto ? "Автопереход: когда трек закончится, включится следующий" : "Автопереход выключен: после трека — тишина";
            if (_track == null)
            {
                PlayerTitle.Text = "Ничего не играет";
                PlayerTime.Text = "0:00 / 0:00";
                PlayerSeek.Value = 0;
                Ui.SetIcon(PlayerPlayBtn, "play-fill");
            }
        }

        // ------------------------------------------------ кнопки
        void PlayerToggle_Click(object sender, RoutedEventArgs e) => PlayerToggle();
        void PlayerNext_Click(object sender, RoutedEventArgs e) => PlayerNext(false);
        void PlayerPrev_Click(object sender, RoutedEventArgs e) => PlayerPrev();

        void PlayerShuffle_Click(object sender, RoutedEventArgs e)
        {
            S.PlayerShuffle = !S.PlayerShuffle;
            S.Save();
            UpdatePlayerButtons();
        }

        void PlayerRepeat_Click(object sender, RoutedEventArgs e)
        {
            S.PlayerRepeat = S.PlayerRepeat switch { "off" => "all", "all" => "one", _ => "off" };
            S.Save();
            UpdatePlayerButtons();
            Notify(PlayerRepeatBtn.ToolTip as string ?? "");
        }

        void PlayerAuto_Click(object sender, RoutedEventArgs e)
        {
            S.PlayerAuto = !S.PlayerAuto;
            S.Save();
            UpdatePlayerButtons();
        }

        void PlayerSeek_Down(object sender, MouseButtonEventArgs e) => _seeking = true;

        void PlayerSeek_Up(object sender, MouseButtonEventArgs e)
        {
            // значение слайдера уже обновилось (клик в точку или перетаскивание ползунка)
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_track != null && Audio.IsPlaying(_track)) Audio.Seek(_track, PlayerSeek.Value);
                _lastProg = PlayerSeek.Value;
                _seeking = false;
            }), System.Windows.Threading.DispatcherPriority.Input);
        }
    }
}
