# TactileUI.Wpf 0.1.0

Independent `net10.0-windows` WPF controls; no application or database dependency.

Add the local NuGet package, then merge `/TactileUI.Wpf;component/Themes/SoftGlass.xaml` in the window or local resource scope. Native controls opt in with `Tactile.Button`, `Tactile.Toggle`, and `Tactile.Switch`; merely referencing the assembly does not replace application styles.

```xml
xmlns:ui="clr-namespace:TactileUI.Wpf;assembly=TactileUI.Wpf"
<ui:SurfaceCard HoverGlowEnabled="True">
    <StackPanel>
        <Button Style="{StaticResource Tactile.Button}" Command="{Binding SaveCommand}" Content="保存" />
        <ui:LiquidSelector ItemsSource="{Binding Filters}" SelectedItem="{Binding SelectedFilter, Mode=TwoWay}" />
        <CheckBox Style="{StaticResource Tactile.Switch}" Content="声音" IsChecked="{Binding IsSoundEnabled}" />
    </StackPanel>
</ui:SurfaceCard>
```

`SurfaceCard` defaults to **style glass**. `BackdropMode="ApplicationBlur"` requires a separate `BackgroundVisual` in the same visual tree that does not contain the card. Only this decorative source is blurred; content is always clear. A requested `SystemBackdrop` deliberately returns style-glass fallback and an explanation in `BackdropStatus`; this version does not alter window transparency or configure DWM. Geometric fusion is a real joining/neck/disconnection transition, without optical refraction or a metaball shader.

The application backdrop follows layout changes, and the visual brush reflects live source content. When a host moves the sampling region using only a `RenderTransform`, call `SurfaceCard.RefreshBackdrop()` after updating that transform. This avoids a permanent frame callback. Set `ShadowEnabled="False"` for compact repeated summaries.

`Motion.IsEnabled="False"` switches control transitions to immediate state. Controls create no global key registrations, rendering subscriptions, background threads, or timers. Commands, data persistence, focus policy between host windows, and global shortcuts belong to the host. `FusionFilter` is intended for a few short labels, not virtualized large collections. `LiquidSelector` and `GlassDock` are similarly compact navigation controls, not data paging controls.

Theme resources include `Tactile.SurfaceBrush`, `InputBrush`, `ForegroundBrush`, `MutedBrush`, `AccentBrush`, `BorderBrush`, `SelectionBrush`, `FusionBrush`, `CornerRadius`, `Spacing`, `Shadow`, and `MotionMilliseconds` (all names prefixed `Tactile.`). See the repository's central tactile UI delivery record for limitations, tested environments and acceptance status.

The shared `Tactile.Shadow` effect is frozen to avoid retaining detached template owners through WPF Freezable inheritance contexts. To customize a single element, clone the effect before assigning and changing it. A replacement shared theme effect should also be frozen before it is used by multiple elements; replace the resource rather than mutating the shared frozen instance.
