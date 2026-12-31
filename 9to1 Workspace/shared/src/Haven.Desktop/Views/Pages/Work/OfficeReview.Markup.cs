namespace Haven.Desktop.Views.Pages.Work;

internal sealed partial class OfficeReview
{
    private const string Markup = """
        <Cui>
          <Actions>
            <Action name="Previous" command="Previous" />
            <Action name="Next" command="Next" />
            <Action name="Retry" command="Retry" />
            <Action name="Confirm" command="Confirm" />
            <Action name="Cancel" command="Cancel" />
          </Actions>
          <Page>
            <Container Type="Grid" RowSizes="Auto 1fr Auto" Padding="20" CellGap="16" Background="{Resource CuiBackgroundBrush}">
              <Container Type="Grid" ColumnSizes="1fr Auto" CellGap="12">
                <Container Type="Vertical Stack" CellGap="4">
                  <Text Text="{Binding Title}" FontSize="21" FontWeight="SemiBold" />
                  <Text Text="{Binding File}" FontSize="14" Foreground="{Resource CuiTextSoftBrush}" TextWrapping="Wrap" />
                </Container>
                <Container Type="Horizontal Stack" Column="1" CellGap="8" VerticalAlignment="Center">
                  <Button Content="Previous" Action="Previous" Active="{Binding Many}"
                          Interactive="{Binding CanGoBack}" AccessibleName="Previous preview page" />
                  <Text Text="{Binding Position}" VerticalAlignment="Center" FontWeight="SemiBold" />
                  <Button Content="Next" Action="Next" Active="{Binding Many}"
                          Interactive="{Binding CanGoForward}" AccessibleName="Next preview page" />
                </Container>
              </Container>
              <Container Type="Grid" Row="1" ColumnSizes="1fr 284" CellGap="18">
                <Container Type="Grid" Background="{Resource CuiPanel2Brush}" CornerRadius="14" Padding="14">
                  <Image Source="{Binding Image}" Active="{Binding HasPreview}" Stretch="Uniform"
                         HorizontalAlignment="Stretch" VerticalAlignment="Stretch" AccessibleName="{Binding Position}" />
                  <Button Content="Retry" Active="{Binding Error}" Action="Retry"
                          HorizontalAlignment="Center" VerticalAlignment="Center" AccessibleName="Retry file review" />
                </Container>
                <Container Type="Vertical Stack" Column="1" CellGap="12" Padding="2 6 8 10"
                           VerticalScrolling="True" HorizontalScrolling="False" ScrollBarThickness="6">
                  <Text Text="Name of copy" Active="{Binding Naming}" FontWeight="SemiBold" />
                  <Input Type="Text" Value="{Binding Name, Mode=TwoWay}" Active="{Binding Naming}"
                         AccessibleName="Name of native copy" />
                  <Text Text="{Binding Scope}" TextWrapping="Wrap" FontWeight="SemiBold" />
                  <Text Text="{Binding Review}" TextWrapping="Wrap" />
                  <Text Text="{Binding Details}" TextWrapping="Wrap" Foreground="{Resource CuiTextSoftBrush}" />
                </Container>
              </Container>
              <Container Type="Grid" Row="2" ColumnSizes="1fr Auto Auto" CellGap="10">
                <Text Text="{Binding Status}" TextWrapping="Wrap" VerticalAlignment="Center" />
                <Button Column="1" Content="Cancel" Action="Cancel" AccessibleName="Cancel file review" />
                <Button Column="2" Content="{Binding Accept}" Action="Confirm" Interactive="{Binding CanProceed}"
                        AccessibleName="{Binding Accept}" />
              </Container>
            </Container>
          </Page>
        </Cui>
        """;
}
