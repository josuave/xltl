Feature: Sandbox lifecycle

  Scenario: Steps get the sandbox and can drive the UI
    Given the sandbox is running
    When I click "OK"
    Then the click reached the agent

  @no-trace
  Scenario: A second scenario reuses the same sandbox
    Given the sandbox is running
    Then the sandbox is the shared one
