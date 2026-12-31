using System;
using System.Collections.Generic;
using System.Linq;

namespace Swipe
{
    public enum Move { Delete, Keep, Later }

    // Правила разбора: очередь, решения, отмена. Файлы здесь не меняются.
    public sealed class Session
    {
        sealed class Step { public Card Card; public Move Move; public List<string> Kept; }

        readonly Store store; readonly Func<long> binCapacity;
        public readonly List<Card> Queue = new List<Card>();
        public readonly List<Card> ToBin = new List<Card>();
        public readonly List<Card> Later = new List<Card>();
        public readonly List<Card> TooBig = new List<Card>();
        public readonly List<DupSet> Dups = new List<DupSet>();
        readonly List<DupSet> waiting = new List<DupSet>();
        readonly Stack<Step> undo = new Stack<Step>();
        readonly HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Card Current { get; private set; }
        public Kind? Filter;
        public string Notice;

        public Session(Store s, Func<long> capacity)
        {
            store = s; binCapacity = capacity;
            foreach (var c in s.LoadList()) if (c.Items.Count > 0 && c.Items.All(i => i.Path != null) && c.Items.Any(i => Fs.Exists(i.Path))) ToBin.Add(c);
        }

        public long Selected { get { return ToBin.Sum(c => c.Gain); } }
        public bool CanUndo { get { return undo.Count > 0; } }

        bool Known(string path)
        {
            return done.Contains(path) || store.IsKept(path) || ToBin.Any(c => c.Items.Any(i => Guard.Same(i.Path, path)) || (c.Keep != null && Guard.Same(c.Keep.Path, path)))
                || Later.Any(c => c.Items.Any(i => Guard.Same(i.Path, path)));
        }

        public void Add(Card c)
        {
            if (c.Items.Count > 1 && c.Hash == null) c.Items.RemoveAll(i => Known(i.Path));
            if (c.Items.Count == 0 || store.IsKept(c.Key) || Known(c.Items[0].Path)) return;
            if (c.Kind == Kind.Temp && c.Items.Count > 1) c.Inside = c.Inside.Where(p => c.Items.Any(i => i.Path == p.Path)).ToList();
            long cap = binCapacity();
            if (cap > 0 && c.Items.Any(i => i.Size > cap)) { TooBig.Add(c); return; }
            Queue.Add(c);
            if (Current == null) Next();
        }

        public void Add(DupSet d)
        {
            Dups.Add(d);
            if (Current != null && Has(Current, d)) { waiting.Add(d); return; } // карточку под рукой не подменяем
            Resolve(d);
        }

        static bool Has(Card c, DupSet d) { return c.Hash == null && c.Items.Any(i => d.Members.Any(m => Guard.Same(m.Path, i.Path))); }

        public int TwinsOf(Card c) { var d = waiting.FirstOrDefault(x => Has(c, x)); return d == null ? 0 : d.Members.Count(m => !done.Contains(m.Path)) - 1; }

        // Из одинаковых файлов один всегда остаётся.
        void Resolve(DupSet d)
        {
            Queue.RemoveAll(c => Has(c, d));
            Later.RemoveAll(c => Has(c, d));
            TooBig.RemoveAll(c => Has(c, d));
            if (store.IsKept("h:" + d.Hash)) return;
            Rescue(d);
            var alive = d.Members.Where(m => !InBin(m.Path) && !done.Contains(m.Path)).ToList();
            if (alive.Count == 0) return;
            var kept = alive.Where(m => store.IsKept(m.Path)).ToList();
            var keep = kept.Count > 0 ? kept[0] : Scanner.BestKeep(alive);
            var extra = alive.Where(m => m != keep && !kept.Contains(m)).ToList();
            if (extra.Count == 0) return;
            Add(MakeDup(d, keep, extra));
        }

        public static Card MakeDup(DupSet d, Item keep, List<Item> extra)
        {
            var c = new Card { Kind = Kind.Copies, Hash = d.Hash, Keep = keep, Items = extra };
            c.Title = System.IO.Path.GetFileName(keep.Path);
            c.Where = System.IO.Path.GetDirectoryName(keep.Path);
            c.When = keep.Mtime;
            c.Why = Say.Count(extra.Count + 1, "одинаковый файл", "одинаковых файла", "одинаковых файлов") + ", один останется";
            return c;
        }

        bool InBin(string path) { return ToBin.Any(c => c.Items.Any(i => Guard.Same(i.Path, path))); }

        // Если все одинаковые файлы оказались в списке по одному, лучший из них возвращается.
        public void Rescue(DupSet d)
        {
            var alive = d.Members.Where(m => !done.Contains(m.Path) && Fs.Exists(m.Path)).ToList();
            if (alive.Count == 0 || alive.Any(m => !InBin(m.Path))) return;
            var best = Scanner.BestKeep(alive);
            foreach (var c in ToBin.Where(c => c.Items.Any(i => Guard.Same(i.Path, best.Path))).ToList())
            {
                c.Items.RemoveAll(i => Guard.Same(i.Path, best.Path));
                if (c.Items.Count == 0) ToBin.Remove(c);
            }
            Notice = "Последняя копия оставлена: " + System.IO.Path.GetFileName(best.Path);
            Save();
        }
        public void RescueAll() { foreach (var d in Dups) Rescue(d); }

        public void ChooseKeep(Card c, Item keep)
        {
            if (c.Hash == null || !c.Items.Contains(keep)) return;
            c.Items[c.Items.IndexOf(keep)] = c.Keep; c.Keep = keep;
            c.Title = System.IO.Path.GetFileName(keep.Path); c.Where = System.IO.Path.GetDirectoryName(keep.Path); c.When = keep.Mtime;
        }

        public void Next()
        {
            Card best = null;
            foreach (var c in Queue) if ((Filter == null || c.Kind == Filter) && (best == null || c.Gain > best.Gain)) best = c;
            if (best != null) Queue.Remove(best);
            Current = best;
        }

        public Card Peek()
        {
            Card best = null;
            foreach (var c in Queue) if ((Filter == null || c.Kind == Filter) && (best == null || c.Gain > best.Gain)) best = c;
            return best;
        }

        public void SetFilter(Kind? k)
        {
            Filter = k;
            if (Current != null && (k == null || Current.Kind == k)) return;
            if (Current != null) Queue.Add(Current);
            Next();
        }

        public void Decide(Move m)
        {
            if (Current == null) return;
            var s = new Step { Card = Current, Move = m };
            if (m == Move.Delete) { ToBin.Add(Current); Save(); }
            else if (m == Move.Keep) s.Kept = store.Keep(Store.KeysOf(Current));
            else Later.Add(Current);
            undo.Push(s);
            Current = null;
            Next();
            Settle();
        }

        void Settle()
        {
            foreach (var d in waiting.ToList())
                if (Current == null || !Has(Current, d)) { waiting.Remove(d); Resolve(d); }
            if (Current == null) Next();
        }

        // Возвращает направление отменённого свайпа или null.
        public Move? Undo()
        {
            while (undo.Count > 0)
            {
                var s = undo.Pop();
                if (s.Move == Move.Delete) { if (!ToBin.Remove(s.Card)) continue; Save(); }
                else if (s.Move == Move.Keep) store.Forget(s.Kept);
                else if (!Later.Remove(s.Card)) continue;
                if (Current != null) Queue.Add(Current);
                if (Filter != null && s.Card.Kind != Filter) Filter = null;
                Current = s.Card;
                return s.Move;
            }
            return null;
        }

        // Вернуть из списка в очередь.
        public void Release(Card c)
        {
            if (!ToBin.Remove(c)) return;
            Queue.Add(c); Save();
            if (Current == null) Next();
        }

        public void BringLater()
        {
            foreach (var c in Later) Queue.Add(c);
            Later.Clear(); Filter = null;
            if (Current == null) Next();
        }

        // После отправки в корзину: ушедшее забываем, остальное остаётся в списке.
        public void Applied(IEnumerable<Outcome> outs)
        {
            foreach (var o in outs)
            {
                if (o.State == State.Binned || o.State == State.Missing || o.State == State.Changed)
                {
                    o.Card.Items.Remove(o.Item);
                    if (o.State != State.Changed) done.Add(o.Item.Path);
                    if (o.Card.Items.Count == 0) ToBin.Remove(o.Card);
                }
                if (o.State == State.Binned && o.Card.Keep != null) store.Keep(new[] { o.Card.Keep.Path });
            }
            undo.Clear();
            Save();
        }

        public void Restored(IEnumerable<Outcome> outs) { foreach (var o in outs) done.Remove(o.Item.Path); }

        public void Save() { try { store.SaveList(ToBin); } catch (Exception ex) { Log.Write("list: " + ex.Message); } }
    }
}
